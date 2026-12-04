using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using SearchBrowser.Models;
using SearchBrowser.Services;
using OperationCanceledException = System.OperationCanceledException;
using AApplication = Android.App.Application;

namespace Xer.Mobile.Services;

public enum AppUpdateStatus
{
    Idle, Checking, UpdateAvailable, Downloading, Verifying, UpToDate, Incompatible,
    AwaitingSystemConfirmation, Installing, Installed, Cancelled, Error, SourceNotConfigured
}

/// <summary>User-triggered direct APK updates. Android remains the final signature and installation authority.</summary>
public sealed class AndroidAppUpdateService : ObservableObject
{
    private const string PendingVersionKey = "Update.PendingVersionCode";
    private const string PendingSessionKey = "Update.PendingSessionId";
    private const string LastCheckKey = "Update.LastSuccessfulCheckUtc";
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromMinutes(5) };
    private CancellationTokenSource? _operation;
    private string? _pendingApk;
    private long _targetCode;
    private int _sessionId = -1;
    private readonly SemaphoreSlim _installLock = new(1, 1);
    private AppUpdateStatus _status;
    private string _message = "Check for updates when you are ready.";
    private string? _latestVersion;
    private string _releaseNotes = "";
    private double _progress;
    private DateTimeOffset? _lastSuccessfulCheck;
    public static AndroidAppUpdateService? Current { get; private set; }

    public AppUpdateStatus Status { get => _status; private set { SetProperty(ref _status, value); OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(CanCancel)); } }
    public string Message { get => _message; private set => SetProperty(ref _message, value); }
    public string? LatestVersion { get => _latestVersion; private set => SetProperty(ref _latestVersion, value); }
    public string ReleaseNotes { get => _releaseNotes; private set => SetProperty(ref _releaseNotes, value); }
    public double Progress { get => _progress; private set => SetProperty(ref _progress, value); }
    public DateTimeOffset? LastSuccessfulCheck { get => _lastSuccessfulCheck; private set => SetProperty(ref _lastSuccessfulCheck, value); }
    public string InstalledVersion => $"{AppInfo.Current.VersionString} (build {InstalledVersionCode})";
    public long InstalledVersionCode => long.TryParse(AppInfo.Current.BuildString, out var code) ? code : throw new InvalidOperationException("Installed Android version code is unavailable.");
    public bool IsBusy => Status is AppUpdateStatus.Checking or AppUpdateStatus.UpdateAvailable or AppUpdateStatus.Downloading or AppUpdateStatus.Verifying or AppUpdateStatus.AwaitingSystemConfirmation or AppUpdateStatus.Installing;
    public bool CanCancel => _operation != null && Status is AppUpdateStatus.Checking or AppUpdateStatus.UpdateAvailable or AppUpdateStatus.Downloading or AppUpdateStatus.Verifying;
    public bool NeedsInstallPermission => Status == AppUpdateStatus.AwaitingSystemConfirmation && _pendingApk != null;

    public AndroidAppUpdateService()
    {
        Current = this;
        var saved = Preferences.Default.Get(LastCheckKey, "");
        if (DateTimeOffset.TryParse(saved, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last)) _lastSuccessfulCheck = last;
    }

    private void Show(AppUpdateStatus status, string message)
    {
        void Apply() { Status = status; Message = message; }
        if (MainThread.IsMainThread) Apply(); else MainThread.BeginInvokeOnMainThread(Apply);
    }

    public async Task CheckAndUpdateAsync(Func<long, Task<bool>> confirmMetered)
    {
        if (IsBusy || _operation != null) return;
        _operation = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var token = _operation.Token;
        try
        {
            LatestVersion = null;
            ReleaseNotes = "";
            Progress = 0;
            Show(AppUpdateStatus.Checking, "Checking official Android releases…");
            var repository = ReleaseUpdateService.GetConfiguredReleaseRepository(typeof(AndroidAppUpdateService).Assembly);
            if (!AndroidReleaseCatalog.IsRepository(repository))
            {
                Show(AppUpdateStatus.SourceNotConfigured, "Update source not configured. Configure the official release repository.");
                return;
            }
            var manager = AApplication.Context.PackageManager!;
            string? installer;
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
                installer = manager.GetInstallSourceInfo(AApplication.Context.PackageName!).InstallingPackageName;
            else
            {
#pragma warning disable CS0618, CA1422
                installer = manager.GetInstallerPackageName(AApplication.Context.PackageName!);
#pragma warning restore CS0618, CA1422
            }
            if (installer == "com.android.vending")
            {
                Show(AppUpdateStatus.SourceNotConfigured, "This copy was installed by Google Play. Play In-App Updates is not configured; use Google Play to update this copy.");
                return;
            }
            var artifacts = new List<AndroidReleaseArtifact>();
            // Enumerate the stable channel rather than interpreting the desktop release tag as an Android version.
            // Bound metadata to 100 releases; refuse a no-update result if that limit is reached.
            for (int page = 1; page <= 5; page++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}/releases?per_page=20&page={page}");
                request.Headers.UserAgent.ParseAdd("Xer-Android/" + AppInfo.Current.VersionString);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var json = await ReadMetadataAsync(response, timeout.Token).ConfigureAwait(false);
                artifacts.AddRange(AndroidReleaseCatalog.Parse(json, repository));
                using var list = System.Text.Json.JsonDocument.Parse(json);
                if (list.RootElement.GetArrayLength() < 20) break;
                if (page == 5) throw new InvalidDataException("Release history exceeds the supported check limit; a complete update check could not be performed.");
            }
            if (artifacts.Count == 0)
            {
                Show(AppUpdateStatus.Incompatible, "No official stable Android APK is available. Desktop releases are not Android updates.");
                return;
            }
            bool compatibleSeen = false;
            string? incompatibility = null;
            long bestCode = -1;
            string? bestPath = null;
            string? bestVersion = null;
            string bestNotes = "";
            try
            {
                foreach (var artifact in artifacts)
                {
                    token.ThrowIfCancellationRequested();
                    if ((AApplication.Context.GetSystemService(Context.ConnectivityService) as global::Android.Net.ConnectivityManager)?.IsActiveNetworkMetered == true &&
                        !await MainThread.InvokeOnMainThreadAsync(() => confirmMetered(artifact.Size)))
                        throw new OperationCanceledException(token);
                    var path = Path.Combine(FileSystem.CacheDirectory, "xer-update-" + Guid.NewGuid().ToString("N") + ".apk");
                    try
                    {
                        Show(AppUpdateStatus.Downloading, $"Downloading official APK ({artifact.Size / 1048576d:F1} MB) to inspect its Android version code…");
                        await DownloadAsync(artifact, path, token).ConfigureAwait(false);
                        Show(AppUpdateStatus.Verifying, "Verifying digest, package, signing identity, Android version and architecture…");
                        var candidate = await Task.Run(() => ValidateApk(path), token).ConfigureAwait(false);
                        if (candidate.Code > bestCode)
                        {
                            if (bestPath != null) File.Delete(bestPath);
                            bestCode = candidate.Code;
                            bestVersion = candidate.Name;
                            bestNotes = artifact.ReleaseNotes;
                            bestPath = path;
                            path = "";
                        }
                        compatibleSeen = true;
                    }
                    catch (IncompatibleApkException ex) { incompatibility = ex.Message; }
                    finally { if (path.Length > 0 && File.Exists(path)) File.Delete(path); }
                }
                if (!compatibleSeen)
                {
                    Show(AppUpdateStatus.Incompatible, incompatibility ?? "No compatible signed Android update is available.");
                    return;
                }
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    LatestVersion = $"{bestVersion} (build {bestCode})";
                    ReleaseNotes = bestNotes;
                    LastSuccessfulCheck = DateTimeOffset.UtcNow;
                    Preferences.Default.Set(LastCheckKey, LastSuccessfulCheck.Value.ToString("O", CultureInfo.InvariantCulture));
                });
                if (bestCode <= InstalledVersionCode)
                {
                    Show(AppUpdateStatus.UpToDate, $"You're up to date. Installed {InstalledVersion}.");
                    return;
                }
                token.ThrowIfCancellationRequested();
                _targetCode = bestCode;
                _pendingApk = bestPath;
                bestPath = null;
                Show(AppUpdateStatus.UpdateAvailable, $"Verified update: {bestVersion} (build {bestCode}). Preparing Android installation…");
                await MainThread.InvokeOnMainThreadAsync(ContinueInstallationAsync);
            }
            finally { if (bestPath != null && File.Exists(bestPath)) File.Delete(bestPath); }
        }
        catch (OperationCanceledException)
        {
            CleanupPendingFile();
            Show(AppUpdateStatus.Cancelled, "Update check or download cancelled, or its timeout expired. You can retry.");
        }
        catch (HttpRequestException)
        {
            CleanupPendingFile();
            Show(AppUpdateStatus.Error, "Could not reach the official release source. Check your connection and retry.");
        }
        catch (InvalidDataException ex)
        {
            CleanupPendingFile();
            Show(AppUpdateStatus.Error, ex.Message);
        }
        catch (IOException)
        {
            CleanupPendingFile();
            Show(AppUpdateStatus.Error, "Update file or metadata could not be read. Check available storage and retry.");
        }
        catch (Exception)
        {
            CleanupPendingFile();
            Show(AppUpdateStatus.Error, "The update could not be verified or started. No installation was requested. Retry or check the official release configuration.");
        }
        finally
        {
            _operation.Dispose();
            _operation = null;
            MainThread.BeginInvokeOnMainThread(() => OnPropertyChanged(nameof(CanCancel)));
        }
    }

    private static async Task<string> ReadMetadataAsync(HttpResponseMessage response, CancellationToken token)
    {
        const int limit = 2 * 1024 * 1024;
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Release metadata too large.");
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var memory = new MemoryStream();
        var buffer = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(buffer, token)) > 0)
        {
            if (memory.Length + read > limit) throw new InvalidDataException("Release metadata too large.");
            memory.Write(buffer, 0, read);
        }
        return System.Text.Encoding.UTF8.GetString(memory.ToArray());
    }

    private async Task DownloadAsync(AndroidReleaseArtifact artifact, string path, CancellationToken token)
    {
        var url = artifact.Url;
        HttpResponseMessage? response = null;
        try
        {
            for (int hop = 0; hop < 5; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd("Xer-Android/" + AppInfo.Current.VersionString);
                response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if ((int)response.StatusCode is >= 300 and < 400)
                {
                    var next = response.Headers.Location;
                    if (next == null) throw new InvalidDataException("Invalid release redirect.");
                    if (!next.IsAbsoluteUri) next = new Uri(url, next);
                    if (!AndroidReleaseCatalog.IsRedirectUrl(next)) throw new InvalidDataException("Unexpected release redirect host.");
                    url = next;
                    response.Dispose(); response = null;
                    continue;
                }
                break;
            }
            if (response == null) throw new InvalidDataException("Too many download redirects.");
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length && length != artifact.Size)
                throw new InvalidDataException("APK size does not match authenticated metadata.");
            if (new Java.IO.File(FileSystem.CacheDirectory).UsableSpace < artifact.Size * 2 + 16 * 1048576)
                throw new IOException("Insufficient storage.");
            await using var input = await response.Content.ReadAsStreamAsync(token);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[65536];
            long total = 0;
            int read;
            long lastPercent = -1;
            while ((read = await input.ReadAsync(buffer, token)) > 0)
            {
                total += read;
                if (total > artifact.Size) throw new InvalidDataException("APK exceeds expected size.");
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), token);
                long percent = total * 100 / artifact.Size;
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    double progress = (double)total / artifact.Size;
                    MainThread.BeginInvokeOnMainThread(() => Progress = progress);
                }
            }
            if (total != artifact.Size || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(artifact.Sha256)))
                throw new InvalidDataException("APK digest or size mismatch.");
        }
        finally { response?.Dispose(); }
    }

    private sealed class IncompatibleApkException(string message) : Exception(message);

    private static (long Code, string Name) ValidateApk(string path)
    {
        var manager = AApplication.Context.PackageManager!;
        var flags = OperatingSystem.IsAndroidVersionAtLeast(28) ? PackageInfoFlags.SigningCertificates : PackageInfoFlags.Signatures;
#pragma warning disable CS0618
        using var candidate = manager.GetPackageArchiveInfo(path, flags) ?? throw new IncompatibleApkException("Release is not a readable Android APK.");
        using var installed = manager.GetPackageInfo(AApplication.Context.PackageName!, flags)!;
#pragma warning restore CS0618
        if (candidate.PackageName != installed.PackageName) throw new IncompatibleApkException("Release package identity does not match Xer.");
        static string[] Signers(PackageInfo info)
        {
#pragma warning disable CS0618
            var signatures = OperatingSystem.IsAndroidVersionAtLeast(28) ? info.SigningInfo?.GetApkContentsSigners() : info.Signatures;
#pragma warning restore CS0618
            return signatures?.Select(s => Convert.ToHexString(SHA256.HashData(s.ToByteArray()!))).Order(StringComparer.Ordinal).ToArray() ?? [];
        }
        var expected = Signers(installed);
        if (expected.Length == 0 || !expected.SequenceEqual(Signers(candidate)))
            throw new IncompatibleApkException("The release signing certificate differs from this installed copy. A compatible signed release is required; your data has not been changed.");
        if (candidate.ApplicationInfo == null || (int)candidate.ApplicationInfo.MinSdkVersion > (int)Build.VERSION.SdkInt)
            throw new IncompatibleApkException("This release requires a newer Android version.");
        using var zip = ZipFile.OpenRead(path);
        var abis = zip.Entries.Select(e => e.FullName.Split('/')).Where(p => p.Length >= 3 && p[0] == "lib" && p[^1].EndsWith(".so", StringComparison.Ordinal)).Select(p => p[1]).Distinct().ToArray();
        if (abis.Length > 0 && !(Build.SupportedAbis ?? []).Intersect(abis, StringComparer.Ordinal).Any())
            throw new IncompatibleApkException("This release does not support this device's architecture.");
#pragma warning disable CS0618
        long code = OperatingSystem.IsAndroidVersionAtLeast(28) ? candidate.LongVersionCode : candidate.VersionCode;
#pragma warning restore CS0618
        if (code <= 0) throw new IncompatibleApkException("The APK has no valid Android version code.");
        return (code, candidate.VersionName ?? code.ToString(CultureInfo.InvariantCulture));
    }

    public async Task ContinueInstallationAsync()
    {
        if (!await _installLock.WaitAsync(0)) return;
        try
        {
        if (_pendingApk == null) return;
        if (!AApplication.Context.PackageManager!.CanRequestPackageInstalls())
        {
            Show(AppUpdateStatus.AwaitingSystemConfirmation, "Android requires permission to install this update. Tap Allow installation, enable this source, then return to Xer. You may cancel instead.");
            return;
        }
        Show(AppUpdateStatus.Installing, "Preparing a verified Android installation session�");
        var file = _pendingApk;
        try
        {
            // Recheck immediately before handing the file to Android; never request a downgrade.
            var candidate = await Task.Run(() => ValidateApk(file));
            if (candidate.Code <= InstalledVersionCode) throw new InvalidOperationException("Update is no longer newer.");
            var installer = AApplication.Context.PackageManager.PackageInstaller!;
            using var parameters = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
            parameters.SetAppPackageName(AApplication.Context.PackageName);
            parameters.SetSize(new FileInfo(file).Length);
            _sessionId = installer.CreateSession(parameters);
            Preferences.Default.Set(PendingSessionKey, _sessionId);
            Preferences.Default.Set(PendingVersionKey, _targetCode.ToString(CultureInfo.InvariantCulture));
            await Task.Run(() =>
            {
                using var session = installer.OpenSession(_sessionId)!;
                using (var output = session.OpenWrite("base.apk", 0, new FileInfo(file).Length))
                using (var input = File.OpenRead(file))
                {
                    input.CopyTo(output!);
                    session.Fsync(output!);
                }
                var intent = new Intent(AApplication.Context, typeof(Xer.Mobile.Platforms.Android.UpdateInstallReceiver));
                intent.SetAction(AApplication.Context.PackageName + ".UPDATE_RESULT");
                var flags = PendingIntentFlags.UpdateCurrent;
                if (OperatingSystem.IsAndroidVersionAtLeast(31)) flags |= PendingIntentFlags.Mutable;
                using var callback = PendingIntent.GetBroadcast(AApplication.Context, _sessionId, intent, flags)!;
                session.Commit(callback.IntentSender);
            });
            Show(AppUpdateStatus.AwaitingSystemConfirmation, "Android is verifying the update. Confirm installation in the system prompt. Your app data is preserved.");
            CleanupPendingFile();
        }
        catch (Exception)
        {
            AbandonPendingSession();
            CleanupPendingFile();
            Show(AppUpdateStatus.Error, "Android installation could not start. Check storage and installation permissions, then retry.");
        }
        }
        finally { _installLock.Release(); }
    }

    public void OpenInstallPermission()
    {
        if (!NeedsInstallPermission) return;
        var intent = new Intent(global::Android.Provider.Settings.ActionManageUnknownAppSources,
            global::Android.Net.Uri.Parse("package:" + AApplication.Context.PackageName));
        intent.AddFlags(ActivityFlags.NewTask);
        AApplication.Context.StartActivity(intent);
    }

    public void Cancel()
    {
        if (CanCancel) _operation?.Cancel();
        else if (NeedsInstallPermission)
        {
            CleanupPendingFile();
            Show(AppUpdateStatus.Cancelled, "Installation cancelled. You can check again when ready.");
        }
    }

    public async Task ReconcileAsync()
    {
        OnPropertyChanged(nameof(InstalledVersion));
        var pending = Preferences.Default.Get(PendingVersionKey, "");
        if (long.TryParse(pending, out var target))
        {
            if (InstalledVersionCode >= target)
            {
                Preferences.Default.Remove(PendingVersionKey);
                Preferences.Default.Remove(PendingSessionKey);
                Show(AppUpdateStatus.Installed, $"Update installed. Running {InstalledVersion}.");
            }
            else
            {
                int sessionId = Preferences.Default.Get(PendingSessionKey, -1);
                using var session = AApplication.Context.PackageManager!.PackageInstaller!.GetSessionInfo(sessionId);
                if (session == null)
                {
                    Preferences.Default.Remove(PendingVersionKey);
                    Preferences.Default.Remove(PendingSessionKey);
                    Show(AppUpdateStatus.Cancelled, "The update was not installed. Your existing version and data are intact. Check again to retry.");
                }
                else if (!session.IsSealed && _installLock.CurrentCount > 0)
                {
                    AApplication.Context.PackageManager!.PackageInstaller!.AbandonSession(sessionId);
                    Preferences.Default.Remove(PendingVersionKey);
                    Preferences.Default.Remove(PendingSessionKey);
                    Show(AppUpdateStatus.Error, "Update preparation was interrupted. Your existing version is unchanged. Check again to retry.");
                }
                else if (session.IsSealed) Show(AppUpdateStatus.AwaitingSystemConfirmation, "An Android installation is pending. Complete or cancel it in the system installer.");
            }
        }
        if (NeedsInstallPermission && AApplication.Context.PackageManager!.CanRequestPackageInstalls())
            await ContinueInstallationAsync();
        if (!IsBusy && _operation == null && _installLock.CurrentCount > 0)
            await Task.Run(() =>
            {
                foreach (var file in Directory.EnumerateFiles(FileSystem.CacheDirectory, "xer-update-*.apk"))
                    try { if (file != _pendingApk) File.Delete(file); } catch (IOException) { }
            });
    }

    public void InstallationResult(int status)
    {
        if (status == (int)PackageInstallStatus.Success) _ = ReconcileAsync();
        else
        {
            Preferences.Default.Remove(PendingVersionKey);
            Preferences.Default.Remove(PendingSessionKey);
            Show(status == (int)PackageInstallStatus.FailureAborted ? AppUpdateStatus.Cancelled : AppUpdateStatus.Error,
                status == (int)PackageInstallStatus.FailureAborted ? "Android installation cancelled. Your existing version is unchanged." : "Android could not install the update. Check signing compatibility, storage and system installation permissions.");
        }
    }

    private void CleanupPendingFile()
    {
        if (_pendingApk is { } file)
        {
            try { File.Delete(file); } catch (IOException) { }
            _pendingApk = null;
        }
    }

    private void AbandonPendingSession()
    {
        if (_sessionId >= 0)
        {
            try { AApplication.Context.PackageManager!.PackageInstaller!.AbandonSession(_sessionId); } catch (Java.Lang.Exception) { }
            _sessionId = -1;
        }
        Preferences.Default.Remove(PendingVersionKey);
        Preferences.Default.Remove(PendingSessionKey);
    }
}

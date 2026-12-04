using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SearchBrowser.Installer.Services;

public sealed record ReleasePackageInfo(
    string TagName,
    string PackageUrl,
    string? Sha256Url,
    long? PackageSizeBytes);

public sealed record InstallProgressReport(
    string Stage,
    string Detail,
    double? Percent);

public static class InstallerEngine
{
    public const string PlaceholderRepository = "YOUR_GITHUB_USERNAME/search-browser";
    public const string PackageAssetFileName = "SearchBrowser-win-x64.zip";
    public const string Sha256AssetFileName = "SearchBrowser-win-x64.zip.sha256";
    public const string WebView2BootstrapperUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

    private const long MaxPackageBytes = 512L * 1024L * 1024L;
    private const string WebView2ClientGuid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

    private static readonly Regex RepoSlugRegex = new(
        "^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$",
        RegexOptions.Compiled);

    private static readonly Regex Sha256HexRegex = new(
        "^([0-9a-fA-F]{64})(?:\\s|$)",
        RegexOptions.Compiled);

    private static readonly HttpClient Http = CreateHttpClient();

    public static string InstallRootDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SearchBrowser");

    public static string InstallAppDirectory => App.LaunchOptions.UpdateDirectory ?? Path.Combine(InstallRootDirectory, "App");
    public static string InstallDataDirectory => Path.Combine(InstallRootDirectory, "Data");
    public static string InstalledExePath => Path.Combine(InstallAppDirectory, "Xer.exe");
    public static string InstalledSetupPath => Path.Combine(InstallRootDirectory, "SearchBrowserSetup.exe");

    public static string GetConfiguredRepository(string? overrideRepo = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideRepo))
            return overrideRepo.Trim();

        var attr = typeof(InstallerEngine).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, "SearchBrowserReleaseRepo", StringComparison.OrdinalIgnoreCase));

        return string.IsNullOrWhiteSpace(attr?.Value)
            ? PlaceholderRepository
            : attr.Value.Trim();
    }

    public static bool IsPlaceholderRepository(string? repo) =>
        string.IsNullOrWhiteSpace(repo) ||
        string.Equals(repo.Trim(), PlaceholderRepository, StringComparison.OrdinalIgnoreCase);

    public static bool ValidateRepositorySlug(string? repo) =>
        !IsPlaceholderRepository(repo) &&
        RepoSlugRegex.IsMatch(repo!.Trim());

    public static bool IsInstalled() => File.Exists(InstalledExePath);

    public static string? GetInstalledVersion()
    {
        try
        {
            if (!File.Exists(InstalledExePath))
                return null;
            var info = FileVersionInfo.GetVersionInfo(InstalledExePath);
            return string.IsNullOrWhiteSpace(info.ProductVersion)
                ? info.FileVersion
                : info.ProductVersion.Split('+')[0];
        }
        catch
        {
            return null;
        }
    }

    public static string? FindAdjacentLocalPackageZip()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidate = Path.Combine(baseDir, PackageAssetFileName);
        if (File.Exists(candidate))
            return candidate;

        var procPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(procPath))
        {
            var dir = Path.GetDirectoryName(procPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                var sideBySide = Path.Combine(dir, PackageAssetFileName);
                if (File.Exists(sideBySide))
                    return sideBySide;
            }
        }

        return null;
    }

    public static bool IsTrustedGitHubAssetUri(Uri? uri)
    {
        if (uri == null || !uri.IsAbsoluteUri || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        var host = uri.Host;
        return host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
               host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    public static ReleasePackageInfo ParseGitHubReleaseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var tagName = root.TryGetProperty("tag_name", out var tagProp)
            ? tagProp.GetString()?.Trim() ?? "latest"
            : "latest";

        string? zipUrl = null;
        long? zipSize = null;
        string? shaUrl = null;

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                var url = asset.TryGetProperty("browser_download_url", out var urlProp) ? urlProp.GetString() : null;
                long? size = asset.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out var parsedSize)
                    ? parsedSize
                    : null;

                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                    continue;

                if (string.Equals(name, PackageAssetFileName, StringComparison.OrdinalIgnoreCase))
                {
                    zipUrl = url;
                    zipSize = size;
                }
                else if (string.Equals(name, Sha256AssetFileName, StringComparison.OrdinalIgnoreCase))
                {
                    shaUrl = url;
                }
                else if (zipUrl == null && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    zipUrl = url;
                    zipSize = size;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(zipUrl))
            throw new InvalidOperationException($"Latest GitHub release does not contain {PackageAssetFileName}.");

        if (!Uri.TryCreate(zipUrl, UriKind.Absolute, out var zipUri) || !IsTrustedGitHubAssetUri(zipUri))
            throw new InvalidOperationException("Release download URL did not point to a trusted HTTPS GitHub host.");

        if (!string.IsNullOrWhiteSpace(shaUrl) &&
            (!Uri.TryCreate(shaUrl, UriKind.Absolute, out var shaUri) || !IsTrustedGitHubAssetUri(shaUri)))
        {
            shaUrl = null;
        }

        return new ReleasePackageInfo(tagName, zipUrl, shaUrl, zipSize);
    }

    public static string? ParseExpectedSha256(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return null;

        var match = Sha256HexRegex.Match(content.Trim());
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }

    public static async Task<ReleasePackageInfo> ResolveReleasePackageAsync(
        InstallerLaunchOptions options,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(options.PackageUrlOverride))
        {
            if (!Uri.TryCreate(options.PackageUrlOverride, UriKind.Absolute, out var customUri) ||
                !string.Equals(customUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Custom package URL must use HTTPS.");
            }

            return new ReleasePackageInfo("custom", customUri.ToString(), null, null);
        }

        var repo = GetConfiguredRepository(options.RepoOverride);
        if (!ValidateRepositorySlug(repo))
        {
            throw new InvalidOperationException(
                "GitHub release repository is still set to the placeholder. Build with -GitHubRepo \"owner/repo\" or pass --repo owner/repo.");
        }

        var apiUrl = $"https://api.github.com/repos/{repo}/releases/latest";
        using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        req.Headers.UserAgent.ParseAdd("SearchBrowserSetup/1.4.4");

        using var resp = await Http.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException($"No published GitHub release found for '{repo}'. Create a release and upload {PackageAssetFileName}.");

        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");

        var json = await resp.Content.ReadAsStringAsync(ct);
        return ParseGitHubReleaseJson(json);
    }

    public static async Task InstallOrUpdateAsync(
        InstallerLaunchOptions options,
        bool createDesktopShortcut,
        bool createStartMenuShortcut,
        Func<bool> confirmCloseRunningApp,
        IProgress<InstallProgressReport> progress,
        CancellationToken ct)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"SearchBrowserSetup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        bool preserveRecovery = false;

        try
        {
            string zipPath;
            string? expectedSha256 = null;
            var localZip = FindAdjacentLocalPackageZip();

            if (localZip != null && string.IsNullOrWhiteSpace(options.PackageUrlOverride) &&
                (IsPlaceholderRepository(GetConfiguredRepository(options.RepoOverride)) && string.IsNullOrWhiteSpace(options.RepoOverride)))
            {
                progress.Report(new InstallProgressReport("Preparing package", $"Using local {Path.GetFileName(localZip)}...", null));
                zipPath = localZip;
                var localShaPath = localZip + ".sha256";
                if (File.Exists(localShaPath))
                {
                    var shaText = await File.ReadAllTextAsync(localShaPath, ct);
                    expectedSha256 = ParseExpectedSha256(shaText);
                }
            }
            else
            {
                progress.Report(new InstallProgressReport("Checking release", "Querying latest GitHub release...", null));
                var release = await ResolveReleasePackageAsync(options, ct);

                zipPath = Path.Combine(tempRoot, PackageAssetFileName);
                await DownloadFileAsync(release.PackageUrl, zipPath, release.PackageSizeBytes, progress, ct);

                if (!string.IsNullOrWhiteSpace(release.Sha256Url))
                {
                    progress.Report(new InstallProgressReport("Verifying download", "Downloading SHA-256 checksum...", null));
                    var shaText = await DownloadSmallTextAsync(release.Sha256Url, ct);
                    expectedSha256 = ParseExpectedSha256(shaText);
                    if (string.IsNullOrWhiteSpace(expectedSha256))
                        throw new InvalidOperationException("Downloaded SHA-256 checksum file was invalid.");
                }
            }

            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                progress.Report(new InstallProgressReport("Verifying integrity", "Checking SHA-256 hash...", null));
                var actualSha = await ComputeSha256Async(zipPath, ct);
                if (!string.Equals(actualSha, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Downloaded archive failed SHA-256 verification.");
            }

            var stagingDir = Path.Combine(tempRoot, "staging");
            progress.Report(new InstallProgressReport("Extracting files", "Unpacking Xer...", null));
            await ExtractZipSafelyAsync(zipPath, stagingDir, ct);

            if (!File.Exists(Path.Combine(stagingDir, "Xer.exe")))
                throw new InvalidOperationException("Release archive does not contain Xer.exe.");

            progress.Report(new InstallProgressReport("Checking runtime", "Verifying Microsoft Edge WebView2 Runtime...", null));
            await EnsureWebView2RuntimeAsync(tempRoot, progress, ct);

            progress.Report(new InstallProgressReport("Closing active browser", "Checking for running Xer windows...", null));
            await StopInstalledBrowserProcessesAsync(confirmCloseRunningApp, ct);

            progress.Report(new InstallProgressReport("Installing files", "Updating Xer application folder...", null));
            if (options.UpdateDirectory != null)
                PortableUpdateFiles.Apply(stagingDir, options.UpdateDirectory, options.DataDirectory!, Path.Combine(tempRoot, "backup"));
            else
            {
                Directory.CreateDirectory(InstallRootDirectory);
                Directory.CreateDirectory(InstallDataDirectory);
                SwapStagingIntoAppDirectory(stagingDir);
                CopySelfAsInstalledSetup();
            }

            progress.Report(new InstallProgressReport("Finishing setup", "Creating shortcuts and app registration...", 100));
            if (options.UpdateDirectory == null)
            {
                UpdateShortcuts(createDesktopShortcut, createStartMenuShortcut);
                RegisterInstalledApp();
            }
        }
        catch (AggregateException)
        {
            preserveRecovery = true;
            throw;
        }
        finally
        {
            try
            {
                if (!preserveRecovery && Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // Best-effort cleanup of temp staging files
            }
        }
    }

    public static async Task UninstallAsync(
        bool removeUserData,
        Func<bool> confirmCloseRunningApp,
        IProgress<InstallProgressReport> progress,
        CancellationToken ct)
    {
        progress.Report(new InstallProgressReport("Closing active browser", "Checking for running Xer windows...", null));
        await StopInstalledBrowserProcessesAsync(confirmCloseRunningApp, ct);

        progress.Report(new InstallProgressReport("Removing shortcuts", "Cleaning Desktop and Start Menu shortcuts...", null));
        DeleteShortcuts();
        UnregisterInstalledApp();

        progress.Report(new InstallProgressReport("Removing files", "Deleting Xer application files...", null));
        if (Directory.Exists(InstallAppDirectory))
            Directory.Delete(InstallAppDirectory, recursive: true);

        if (removeUserData && Directory.Exists(InstallDataDirectory))
            Directory.Delete(InstallDataDirectory, recursive: true);

        ScheduleSelfCleanupIfRunningFromInstallRoot(removeUserData);
        progress.Report(new InstallProgressReport("Uninstalled", "Xer has been removed.", 100));
    }

    public static void LaunchInstalledBrowser()
    {
        if (!File.Exists(InstalledExePath))
            return;

        Process.Start(new ProcessStartInfo(InstalledExePath)
        {
            WorkingDirectory = InstallAppDirectory,
            UseShellExecute = true
        });
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
    }

    private static async Task<string> DownloadSmallTextAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("SearchBrowserSetup/1.4.4");
        using var resp = await Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    private static async Task DownloadFileAsync(
        string url,
        string destinationPath,
        long? expectedBytes,
        IProgress<InstallProgressReport> progress,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("SearchBrowserSetup/1.4.4");

        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        var totalBytes = expectedBytes ?? resp.Content.Headers.ContentLength;
        if (totalBytes > MaxPackageBytes)
            throw new InvalidOperationException("Release archive exceeds maximum supported size (512 MB).");

        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(destinationPath);

        var buffer = new byte[64 * 1024];
        long totalRead = 0;
        var sw = Stopwatch.StartNew();

        while (true)
        {
            var read = await src.ReadAsync(buffer, ct);
            if (read == 0)
                break;

            totalRead += read;
            if (totalRead > MaxPackageBytes)
                throw new InvalidOperationException("Release archive exceeds maximum supported size (512 MB).");

            await dst.WriteAsync(buffer.AsMemory(0, read), ct);

            if (sw.ElapsedMilliseconds >= 80 || read == 0)
            {
                sw.Restart();
                var mbRead = totalRead / (1024.0 * 1024.0);
                if (totalBytes is > 0)
                {
                    var mbTotal = totalBytes.Value / (1024.0 * 1024.0);
                    var pct = Math.Clamp(totalRead * 100.0 / totalBytes.Value, 0, 99);
                    progress.Report(new InstallProgressReport(
                        "Downloading Xer",
                        $"{mbRead:0.0} MB of {mbTotal:0.0} MB",
                        pct));
                }
                else
                {
                    progress.Report(new InstallProgressReport(
                        "Downloading Xer",
                        $"{mbRead:0.0} MB downloaded...",
                        null));
                }
            }
        }
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static Task ExtractZipSafelyAsync(string zipPath, string destinationDir, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            Directory.CreateDirectory(destinationDir);
            var destRoot = Path.GetFullPath(destinationDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            using var archive = ZipFile.OpenRead(zipPath);
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();

                var targetPath = Path.GetFullPath(Path.Combine(destRoot, entry.FullName));
                if (!targetPath.StartsWith(destRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Archive entry '{entry.FullName}' points outside the target folder.");

                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(targetPath);
                    continue;
                }

                var parentDir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parentDir))
                    Directory.CreateDirectory(parentDir);

                entry.ExtractToFile(targetPath, overwrite: true);
            }
        }, ct);
    }

    private static async Task EnsureWebView2RuntimeAsync(
        string tempRoot,
        IProgress<InstallProgressReport> progress,
        CancellationToken ct)
    {
        if (IsWebView2RuntimeInstalled())
            return;

        progress.Report(new InstallProgressReport(
            "Installing prerequisite",
            "Downloading Microsoft Edge WebView2 Runtime...",
            null));

        var bootstrapperPath = Path.Combine(tempRoot, "MicrosoftEdgeWebView2Setup.exe");
        await DownloadFileAsync(WebView2BootstrapperUrl, bootstrapperPath, null, progress, ct);

        progress.Report(new InstallProgressReport(
            "Installing prerequisite",
            "Installing Microsoft Edge WebView2 Runtime...",
            null));

        using var proc = Process.Start(new ProcessStartInfo(bootstrapperPath, "/silent /install")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        });
        if (proc != null)
            await proc.WaitForExitAsync(ct);

        if (!IsWebView2RuntimeInstalled())
            throw new InvalidOperationException("Microsoft Edge WebView2 Runtime installation did not complete.");
    }

    private static bool IsWebView2RuntimeInstalled()
    {
        string[] paths =
        [
            $@"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{WebView2ClientGuid}",
            $@"SOFTWARE\Microsoft\EdgeUpdate\Clients\{WebView2ClientGuid}"
        ];

        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (var subPath in paths)
            {
                using var key = root.OpenSubKey(subPath);
                var version = key?.GetValue("pv") as string;
                if (!string.IsNullOrWhiteSpace(version) && version != "0.0.0.0")
                    return true;
            }
        }

        return false;
    }

    private static async Task StopInstalledBrowserProcessesAsync(
        Func<bool> confirmCloseRunningApp,
        CancellationToken ct)
    {
        var matching = FindRunningInstalledProcesses();
        if (matching.Count == 0)
            return;

        if (!confirmCloseRunningApp())
            throw new OperationCanceledException("Installation cancelled while Xer is running.");

        foreach (var proc in matching)
        {
            try
            {
                if (!proc.HasExited)
                    proc.CloseMainWindow();
            }
            catch
            {
            }
        }

        var deadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (FindRunningInstalledProcesses().Count == 0)
                return;
            await Task.Delay(250, ct);
        }

        foreach (var proc in FindRunningInstalledProcesses())
        {
            try
            {
                if (!proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch
            {
            }
        }

        await Task.Delay(350, ct);
    }

    private static List<Process> FindRunningInstalledProcesses()
    {
        var appPrefix = InstallAppDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var results = new List<Process>();
        foreach (var proc in Process.GetProcessesByName("Xer").Concat(Process.GetProcessesByName("SearchBrowser")))
        {
            try
            {
                var path = proc.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(path) &&
                    path.StartsWith(appPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(proc);
                }
                else
                {
                    proc.Dispose();
                }
            }
            catch
            {
                proc.Dispose();
            }
        }
        return results;
    }

    private static void SwapStagingIntoAppDirectory(string stagingDir)
    {
        var backupDir = Path.Combine(InstallRootDirectory, $"App.prev.{Guid.NewGuid():N}");
        bool movedExisting = false;

        try
        {
            if (Directory.Exists(InstallAppDirectory))
            {
                Directory.Move(InstallAppDirectory, backupDir);
                movedExisting = true;
            }

            try
            {
                Directory.Move(stagingDir, InstallAppDirectory);
            }
            catch (IOException)
            {
                CopyDirectoryRecursive(stagingDir, InstallAppDirectory);
            }

            if (movedExisting && Directory.Exists(backupDir))
            {
                try { Directory.Delete(backupDir, recursive: true); } catch { }
            }
        }
        catch
        {
            if (movedExisting && !Directory.Exists(InstallAppDirectory) && Directory.Exists(backupDir))
            {
                try { Directory.Move(backupDir, InstallAppDirectory); } catch { }
            }
            throw;
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var destFile = Path.Combine(destDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }
        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            var destSubDir = Path.Combine(destDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSubDir);
        }
    }

    private static void CopySelfAsInstalledSetup()
    {
        try
        {
            var currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe))
                return;

            if (string.Equals(
                    Path.GetFullPath(currentExe),
                    Path.GetFullPath(InstalledSetupPath),
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            File.Copy(currentExe, InstalledSetupPath, overwrite: true);
        }
        catch
        {
            // Non-fatal: app is still installed even if setup copy is busy
        }
    }

    private static void UpdateShortcuts(bool createDesktop, bool createStartMenu)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null)
            return;

        dynamic shell = Activator.CreateInstance(shellType)!;
        var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var startMenuDir = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        var desktopLnk = Path.Combine(desktopDir, "Xer.lnk");
        var startMenuLnk = Path.Combine(startMenuDir, "Xer.lnk");

        DeleteLegacyShortcut(Path.Combine(desktopDir, "Search Browser.lnk"));
        DeleteLegacyShortcut(Path.Combine(startMenuDir, "Search Browser.lnk"));

        if (createDesktop)
            WriteShortcut(shell, desktopLnk);

        if (createStartMenu)
            WriteShortcut(shell, startMenuLnk);
    }

    private static void DeleteLegacyShortcut(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
        }
    }

    private static void WriteShortcut(dynamic shell, string linkPath)
    {
        var dir = Path.GetDirectoryName(linkPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        dynamic shortcut = shell.CreateShortcut(linkPath);
        shortcut.TargetPath = InstalledExePath;
        shortcut.WorkingDirectory = InstallAppDirectory;
        shortcut.IconLocation = $"{InstalledExePath},0";
        shortcut.Description = "Xer for Windows";
        shortcut.Save();
    }

    private static void DeleteShortcuts()
    {
        string[] paths =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Xer.lnk"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Xer.lnk"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Search Browser.lnk"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Search Browser.lnk")
        ];

        foreach (var path in paths)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
            }
        }
    }

    private static void RegisterInstalledApp()
    {
        using (var uninstall = Registry.CurrentUser.CreateSubKey(
                   @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SearchBrowser"))
        {
            uninstall.SetValue("DisplayName", "Xer");
            uninstall.SetValue("DisplayVersion", GetInstalledVersion() ?? "1.4.4");
            uninstall.SetValue("Publisher", "Xer Contributors");
            uninstall.SetValue("DisplayIcon", InstalledExePath);
            uninstall.SetValue("InstallLocation", InstallRootDirectory);
            uninstall.SetValue("UninstallString", $"\"{InstalledSetupPath}\" --uninstall");
            uninstall.SetValue("NoModify", 1, RegistryValueKind.DWord);
            uninstall.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        foreach (var exeName in new[] { "Xer.exe", "xer.exe", "search.exe", "SearchBrowser.exe" })
        {
            using var appPath = Registry.CurrentUser.CreateSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\App Paths\{exeName}");
            appPath.SetValue(string.Empty, InstalledExePath);
            appPath.SetValue("Path", InstallAppDirectory);
        }
    }

    private static void UnregisterInstalledApp()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SearchBrowser",
                throwOnMissingSubKey: false);
        }
        catch
        {
        }

        foreach (var exeName in new[] { "Xer.exe", "xer.exe", "search.exe", "SearchBrowser.exe" })
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(
                    $@"Software\Microsoft\Windows\CurrentVersion\App Paths\{exeName}",
                    throwOnMissingSubKey: false);
            }
            catch
            {
            }
        }
    }

    private static void ScheduleSelfCleanupIfRunningFromInstallRoot(bool removeRootWhenEmpty)
    {
        try
        {
            var currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe) ||
                !string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(InstalledSetupPath), StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(InstalledSetupPath))
                    File.Delete(InstalledSetupPath);
                if (removeRootWhenEmpty && Directory.Exists(InstallRootDirectory))
                    TryDeleteDirectoryIfEmpty(InstallRootDirectory);
                return;
            }

            var rootQuoted = InstallRootDirectory.Replace("\"", string.Empty);
            var exeQuoted = InstalledSetupPath.Replace("\"", string.Empty);
            var cmdArgs = removeRootWhenEmpty
                ? $"/c ping 127.0.0.1 -n 3 >nul & del /f /q \"{exeQuoted}\" & rmdir \"{rootQuoted}\" 2>nul"
                : $"/c ping 127.0.0.1 -n 3 >nul & del /f /q \"{exeQuoted}\"";

            Process.Start(new ProcessStartInfo("cmd.exe", cmdArgs)
            {
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false
            });
        }
        catch
        {
        }
    }

    private static void TryDeleteDirectoryIfEmpty(string path)
    {
        try
        {
            if (!Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path, recursive: false);
        }
        catch
        {
        }
    }
}

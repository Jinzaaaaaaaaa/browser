using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Web.WebView2.Core;
using SearchBrowser.Models;

namespace SearchBrowser.Services;

/// <summary>
/// Manages per-Space isolated CoreWebView2Environment instances with race-free task caching.
/// </summary>
public sealed class WebViewEnvironmentManager
{
    private readonly StorageService _storage;
    private readonly Func<AppSettings>? _settingsProvider;
    private readonly ConcurrentDictionary<string, Task<CoreWebView2Environment>> _environments = new();
    private readonly ConcurrentDictionary<CoreWebView2Profile, byte> _profiles = new();

    public WebViewEnvironmentManager(StorageService storage, Func<AppSettings>? settingsProvider = null)
    {
        _storage = storage;
        _settingsProvider = settingsProvider;
    }

    public Task<CoreWebView2Environment> GetEnvironmentAsync(Space space)
    {
        var folderName = ResolveSafeFolderName(space);
        return _environments.GetOrAdd("space:" + folderName, _ => CreateEnvironmentAsync(folderName, space.ProxyServer));
    }

    public void InvalidateSpaceEnvironment(Space space)
    {
        var folderName = ResolveSafeFolderName(space);
        _environments.TryRemove("space:" + folderName, out _);
    }

    private static string ResolveSafeFolderName(Space space)
    {
        var folderName = !Space.IsSafeProfileFolder(space.ProfileFolderName) ||
                         space.ProfileFolderName.StartsWith("_private_host", StringComparison.OrdinalIgnoreCase)
            ? Space.SanitizeProfileFolder(space.Name, space.Id)
            : space.ProfileFolderName;
        space.ProfileFolderName = folderName;
        return folderName;
    }

    public Task<CoreWebView2Environment> GetPrivateEnvironmentAsync(string? proxyServer = null)
    {
        var proxy = PrivacyHeaderService.SanitizeProxyServer(proxyServer);
        var proxyHash = string.IsNullOrEmpty(proxy)
            ? string.Empty
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(proxy))).ToLowerInvariant();
        var profileFolder = string.IsNullOrEmpty(proxyHash) ? "_private_host" : $"_private_host_{proxyHash}";
        var cacheKey = string.IsNullOrEmpty(proxyHash) ? "private:default" : $"private:{proxyHash}";
        return _environments.GetOrAdd(cacheKey, _ => CreateEnvironmentAsync(profileFolder, proxy));
    }

    public void RegisterProfile(CoreWebView2Profile profile)
    {
        if (!profile.IsInPrivateModeEnabled)
            _profiles.TryAdd(profile, 0);
    }

    public IReadOnlyList<CoreWebView2Profile> GetInitializedProfiles() => _profiles.Keys.ToList();

    public IReadOnlyList<(string Key, CoreWebView2Environment Environment)> GetInitializedEnvironments()
    {
        var result = new List<(string, CoreWebView2Environment)>();
        foreach (var kv in _environments)
        {
            if (kv.Value.IsCompletedSuccessfully)
                result.Add((kv.Key, kv.Value.Result));
        }
        return result;
    }

    public static string BuildBrowserArguments(AppSettings settings, string? proxyServer = null)
    {
        var args = new List<string>
        {
            "--disable-background-networking",
            "--no-pings"
        };

        var proxy = PrivacyHeaderService.SanitizeProxyServer(proxyServer);
        if (settings.WebRtcIpLeakProtection)
        {
            args.Add(string.IsNullOrEmpty(proxy)
                ? "--force-webrtc-ip-handling-policy=default_public_interface_only"
                : "--force-webrtc-ip-handling-policy=disable_non_proxied_udp");
        }

        if (settings.HardenChromiumFlags)
        {
            args.Add("--disable-domain-reliability");
            args.Add("--disable-sync");
            args.Add("--disable-component-update");
            args.Add("--disable-features=InterestFeedContentSuggestions,OptimizationHints,PrivacySandboxAdsAPIsOverride,BrowsingTopics,AttributionReportingCrossAppWeb,Fledge,InterestGroupStorage,AdInterestGroupAPI");
        }

        if (settings.StreamFriendlyVideoCapture)
        {
            args.Add("--disable-direct-composition-video-overlays");
        }

        var doh = PrivacyHeaderService.SanitizeDohTemplate(settings.CustomDohTemplate);
        if (!string.IsNullOrEmpty(doh))
        {
            args.Add("--dns-over-https-mode=secure");
            args.Add($"--dns-over-https-templates={doh}");
        }

        if (!string.IsNullOrEmpty(proxy))
        {
            args.Add($"--proxy-server={proxy}");
        }

        return string.Join(" ", args);
    }

    private async Task<CoreWebView2Environment> CreateEnvironmentAsync(string folderName, string? proxyServer = null)
    {
        var profilePath = GetContainedProfilePath(folderName);
        Directory.CreateDirectory(profilePath);
        // Reject junctions or symbolic links before passing the folder to WebView2.
        if ((File.GetAttributes(profilePath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Profile folders cannot be symbolic links or junctions.");

        var settings = _settingsProvider?.Invoke() ?? new AppSettings();
        var options = new CoreWebView2EnvironmentOptions
        {
            AreBrowserExtensionsEnabled = true,
            EnableTrackingPrevention = true,
            AdditionalBrowserArguments = BuildBrowserArguments(settings, proxyServer)
        };

        const int maxAttempts = 5;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await CoreWebView2Environment.CreateAsync(null, profilePath, options);
            }
            catch (COMException ex) when (attempt < maxAttempts && ex.HResult == unchecked((int)0x8007139F))
            {
                // Brief backoff when recreating the environment right after disposing panes for a proxy change.
                await Task.Delay(150);
            }
        }
    }

    private string GetContainedProfilePath(string folderName)
    {
        if (!Space.IsSafeProfileFolder(folderName))
            throw new InvalidDataException("Invalid WebView2 profile folder name.");

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_storage.ProfilesDirectory));
        if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The WebView2 Profiles directory cannot be missing, a symbolic link, or a junction.");

        var profilePath = Path.GetFullPath(Path.Combine(root, folderName));
        if (!profilePath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("WebView2 profile folder must stay inside the Profiles directory.");

        if (Directory.Exists(profilePath) && (File.GetAttributes(profilePath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Profile folders cannot be symbolic links or junctions.");

        return profilePath;
    }
}

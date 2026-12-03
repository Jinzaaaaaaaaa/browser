using SearchBrowser.Models;

namespace SearchBrowser.Services;

public sealed record ShieldRecoveryRecommendation(
    bool ShouldPrompt,
    SiteShieldMode? RecommendedMode,
    string Reason,
    bool IsStateSensitive);

/// <summary>
/// Event-driven, confidence-based breakage detector for Adaptive Shield.
/// Never auto-disables Shield, never auto-persists downgrades, and never auto-reloads state-sensitive pages.
/// </summary>
public sealed class AdaptiveShieldService
{
    private const int MaxTrackedTabs = 128;
    private static readonly TimeSpan ReloadWindow = TimeSpan.FromSeconds(15);

    private sealed class TabSignalState
    {
        public string CurrentUrl { get; set; } = string.Empty;
        public string CurrentHost { get; set; } = string.Empty;
        public int BlockedScriptOrFrameCount { get; set; }
        public int BlockedResourceFailureCount { get; set; }
        public int ConsoleErrorAfterBlockCount { get; set; }
        public Queue<DateTimeOffset> ReloadTimestamps { get; } = new();
        public DateTimeOffset LastUpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, TabSignalState> _tabs = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _clock;

    public AdaptiveShieldService(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public void BeginNavigation(string tabId, string? url, string? host)
    {
        if (string.IsNullOrWhiteSpace(tabId))
            return;

        lock (_lock)
        {
            var state = GetOrCreateStateLocked(tabId);
            var normalizedUrl = url ?? string.Empty;
            bool sameUrl = !string.IsNullOrEmpty(state.CurrentUrl) &&
                           string.Equals(state.CurrentUrl, normalizedUrl, StringComparison.OrdinalIgnoreCase);
            if (!sameUrl)
            {
                state.CurrentUrl = normalizedUrl;
                state.CurrentHost = AdBlockService.NormalizeHost(host ?? string.Empty);
                state.BlockedScriptOrFrameCount = 0;
                state.BlockedResourceFailureCount = 0;
                state.ConsoleErrorAfterBlockCount = 0;
                state.ReloadTimestamps.Clear();
            }
            state.LastUpdatedUtc = _clock();
        }
    }

    public void RecordBlockedResource(string tabId, string? pageHost, FilterResourceType resourceType)
    {
        if (string.IsNullOrWhiteSpace(tabId))
            return;

        if (resourceType is not (FilterResourceType.Script or FilterResourceType.Subdocument or FilterResourceType.XmlHttpRequest or FilterResourceType.Fetch))
            return;

        lock (_lock)
        {
            var state = GetOrCreateStateLocked(tabId);
            if (!string.IsNullOrWhiteSpace(pageHost))
                state.CurrentHost = AdBlockService.NormalizeHost(pageHost);
            state.BlockedScriptOrFrameCount++;
            state.LastUpdatedUtc = _clock();
        }
    }

    public void RecordBlockedNavigationFailure(string tabId, string? errorStatus)
    {
        if (string.IsNullOrWhiteSpace(tabId) || string.IsNullOrWhiteSpace(errorStatus))
            return;

        if (!errorStatus.Contains("BLOCKED", StringComparison.OrdinalIgnoreCase) &&
            !errorStatus.Contains("ConnectionAborted", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        lock (_lock)
        {
            var state = GetOrCreateStateLocked(tabId);
            state.BlockedResourceFailureCount++;
            state.LastUpdatedUtc = _clock();
        }
    }

    public void RecordConsoleError(string tabId)
    {
        if (string.IsNullOrWhiteSpace(tabId))
            return;

        lock (_lock)
        {
            if (!_tabs.TryGetValue(tabId, out var state))
                return;

            // Ignore console noise unless Shield actually blocked script/frame resources on this page.
            if (state.BlockedScriptOrFrameCount > 0)
            {
                state.ConsoleErrorAfterBlockCount++;
                state.LastUpdatedUtc = _clock();
            }
        }
    }

    public void RecordUserReload(string tabId, string? url)
    {
        if (string.IsNullOrWhiteSpace(tabId))
            return;

        var now = _clock();
        lock (_lock)
        {
            var state = GetOrCreateStateLocked(tabId);
            if (!string.IsNullOrWhiteSpace(url))
                state.CurrentUrl = url;
            state.ReloadTimestamps.Enqueue(now);
            PruneOldReloadsLocked(state, now);
            state.LastUpdatedUtc = now;
        }
    }

    public void RemoveTab(string tabId)
    {
        if (string.IsNullOrWhiteSpace(tabId))
            return;

        lock (_lock)
        {
            _tabs.Remove(tabId);
        }
    }

    public static bool IsStateSensitiveSession(
        BrowserTab? tab,
        string? url,
        string? host,
        bool hasActiveDownload = false)
    {
        if (hasActiveDownload)
            return true;

        if (tab != null && (tab.IsStateSensitive || tab.IsPlayingAudio))
            return true;

        string? path = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : null;
        return SiteCompatibilityService.IsCheckoutOrAuthPageContext(host ?? uri?.Host, path);
    }

    public ShieldRecoveryRecommendation Evaluate(
        AppSettings settings,
        BrowserTab tab,
        bool hasActiveDownload = false)
    {
        var currentMode = SiteShieldModeStore.GetMode(settings, tab.DisplayHost);
        bool stateSensitive = IsStateSensitiveSession(tab, tab.Url, tab.DisplayHost, hasActiveDownload);

        if (!settings.AdaptiveShieldEnabled ||
            tab.IsNewTabPage ||
            currentMode is SiteShieldMode.Compatible or SiteShieldMode.Off)
        {
            return new ShieldRecoveryRecommendation(false, null, string.Empty, stateSensitive);
        }

        int blockedScriptsOrFrames;
        int blockedFailures;
        int consoleErrorsAfterBlock;
        int recentReloads;
        var now = _clock();

        lock (_lock)
        {
            if (!_tabs.TryGetValue(tab.Id, out var state))
                return new ShieldRecoveryRecommendation(false, null, string.Empty, stateSensitive);

            PruneOldReloadsLocked(state, now);
            blockedScriptsOrFrames = state.BlockedScriptOrFrameCount;
            blockedFailures = state.BlockedResourceFailureCount;
            consoleErrorsAfterBlock = state.ConsoleErrorAfterBlockCount;
            recentReloads = state.ReloadTimestamps.Count;
        }

        // Require corroborated evidence so single console errors or plain reloads cannot manipulate Shield.
        if (blockedScriptsOrFrames <= 0)
            return new ShieldRecoveryRecommendation(false, null, string.Empty, stateSensitive);

        bool corroboratedByReloads = recentReloads >= 2;
        bool corroboratedByNetworkBlockFailure = blockedScriptsOrFrames >= 2 && blockedFailures >= 1;
        bool corroboratedByReloadAndScriptError = recentReloads >= 1 && consoleErrorsAfterBlock >= 1 && blockedScriptsOrFrames >= 2;

        if (!corroboratedByReloads && !corroboratedByNetworkBlockFailure && !corroboratedByReloadAndScriptError)
            return new ShieldRecoveryRecommendation(false, null, string.Empty, stateSensitive);

        string reason = corroboratedByNetworkBlockFailure
            ? $"{blockedScriptsOrFrames} blocked scripts/frames coincided with load failures."
            : corroboratedByReloadAndScriptError
                ? $"{blockedScriptsOrFrames} blocked scripts/frames coincided with script errors and reload."
                : $"{blockedScriptsOrFrames} blocked scripts/frames with repeated reloads.";

        return new ShieldRecoveryRecommendation(
            ShouldPrompt: true,
            RecommendedMode: SiteShieldMode.Compatible,
            Reason: reason,
            IsStateSensitive: stateSensitive);
    }

    private TabSignalState GetOrCreateStateLocked(string tabId)
    {
        if (_tabs.TryGetValue(tabId, out var existing))
            return existing;

        if (_tabs.Count >= MaxTrackedTabs)
        {
            string? oldestKey = null;
            DateTimeOffset oldestTime = DateTimeOffset.MaxValue;
            foreach (var kv in _tabs)
            {
                if (kv.Value.LastUpdatedUtc < oldestTime)
                {
                    oldestTime = kv.Value.LastUpdatedUtc;
                    oldestKey = kv.Key;
                }
            }
            if (oldestKey != null)
                _tabs.Remove(oldestKey);
        }

        var created = new TabSignalState();
        _tabs[tabId] = created;
        return created;
    }

    private static void PruneOldReloadsLocked(TabSignalState state, DateTimeOffset now)
    {
        while (state.ReloadTimestamps.TryPeek(out var ts) && now - ts > ReloadWindow)
            state.ReloadTimestamps.Dequeue();
    }
}

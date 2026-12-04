using Microsoft.Web.WebView2.Core;

namespace SearchBrowser.Services;

/// <summary>
/// Action to take when a WebView2 navigation completes with an error.
/// </summary>
public enum DownloadNavigationFailureDecision
{
    AbortedForDownload,
    Suppress,
    Defer,
    ShowImmediately
}

/// <summary>
/// Correlates WebView2 navigation lifecycles with DownloadStarting events so download
/// handoffs never flash or get stuck on a false ERR_CONNECTION_ABORTED error screen,
/// regardless of whether DownloadStarting arrives before or after NavigationCompleted.
/// </summary>
public sealed class DownloadNavigationTracker : IDisposable
{
    public static readonly TimeSpan DefaultGracePeriod = TimeSpan.FromMilliseconds(350);

    private CancellationTokenSource? _pendingFailureCts;
    private bool _downloadClaimed;
    private long? _pendingFailureGeneration;
    private long? _shownErrorGeneration;
    private CoreWebView2WebErrorStatus? _shownErrorStatus;
    private bool _disposed;

    public long ActiveGeneration { get; private set; }
    public bool IsDownloadClaimedForActiveGeneration => _downloadClaimed;

    public void BeginNavigation(long generation)
    {
        if (_disposed)
            return;

        CancelPendingFailure();
        ActiveGeneration = generation;
        _downloadClaimed = false;
        _shownErrorGeneration = null;
        _shownErrorStatus = null;
    }

    public void Reset()
    {
        CancelPendingFailure();
        ActiveGeneration = 0;
        _downloadClaimed = false;
        _shownErrorGeneration = null;
        _shownErrorStatus = null;
    }

    public void OnNavigationSucceeded(long generation)
    {
        if (generation != ActiveGeneration)
            return;

        CancelPendingFailure();
        _shownErrorGeneration = null;
        _shownErrorStatus = null;
    }

    public DownloadNavigationFailureDecision EvaluateNavigationFailure(
        long generation,
        CoreWebView2WebErrorStatus status,
        int httpStatusCode,
        bool hasPendingHttpsFallback)
    {
        if (generation == ActiveGeneration && _downloadClaimed)
            return DownloadNavigationFailureDecision.AbortedForDownload;

        bool wouldAct = (hasPendingHttpsFallback && NavigationErrorFormatter.IsHttpsUpgradeFailure(status)) ||
                        NavigationErrorFormatter.ShouldShowErrorPage(status, httpStatusCode, downloadStarted: false);
        if (!wouldAct)
            return DownloadNavigationFailureDecision.Suppress;

        return status == CoreWebView2WebErrorStatus.ConnectionAborted
            ? DownloadNavigationFailureDecision.Defer
            : DownloadNavigationFailureDecision.ShowImmediately;
    }

    public CancellationToken BeginPendingFailure(long generation)
    {
        CancelPendingFailure();
        if (_disposed)
            return new CancellationToken(canceled: true);

        _pendingFailureGeneration = generation;
        _pendingFailureCts = new CancellationTokenSource();
        return _pendingFailureCts.Token;
    }

    public bool TryConsumePendingFailure(long generation)
    {
        if (_disposed || _downloadClaimed || ActiveGeneration != generation || _pendingFailureGeneration != generation)
            return false;

        CancelPendingFailure();
        return true;
    }

    public void MarkErrorShown(long generation, CoreWebView2WebErrorStatus status)
    {
        if (_disposed || generation != ActiveGeneration)
            return;

        CancelPendingFailure();
        _shownErrorGeneration = generation;
        _shownErrorStatus = status;
    }

    public void ClearShownError()
    {
        _shownErrorGeneration = null;
        _shownErrorStatus = null;
    }

    /// <summary>
    /// Records that WebView2 claimed the current navigation as a download.
    /// Returns true if a deferred failure or false error page for the active navigation
    /// must be cleared and the pane restored.
    /// </summary>
    public bool MarkDownloadStarting()
    {
        if (_disposed)
            return false;

        _downloadClaimed = true;
        bool hadPendingFailure = _pendingFailureGeneration == ActiveGeneration;
        bool hadShownDownloadError = _shownErrorGeneration == ActiveGeneration &&
            _shownErrorStatus is CoreWebView2WebErrorStatus.ConnectionAborted or CoreWebView2WebErrorStatus.OperationCanceled;

        CancelPendingFailure();
        if (hadShownDownloadError)
        {
            _shownErrorGeneration = null;
            _shownErrorStatus = null;
        }

        return hadPendingFailure || hadShownDownloadError;
    }

    public void CancelPendingFailure()
    {
        _pendingFailureGeneration = null;
        if (_pendingFailureCts == null)
            return;

        try { _pendingFailureCts.Cancel(); } catch { }
        try { _pendingFailureCts.Dispose(); } catch { }
        _pendingFailureCts = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Reset();
    }
}

using Microsoft.Web.WebView2.Core;
using SearchBrowser.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class DownloadNavigationTrackerTests
{
    [Fact]
    public void DownloadStartingBeforeNavigationCompleted_AbortsForDownloadWithoutError()
    {
        using var tracker = new DownloadNavigationTracker();
        tracker.BeginNavigation(1);

        bool shouldRecoverPane = tracker.MarkDownloadStarting();
        Assert.False(shouldRecoverPane);
        Assert.True(tracker.IsDownloadClaimedForActiveGeneration);

        var decision = tracker.EvaluateNavigationFailure(
            generation: 1,
            status: CoreWebView2WebErrorStatus.ConnectionAborted,
            httpStatusCode: 0,
            hasPendingHttpsFallback: false);

        Assert.Equal(DownloadNavigationFailureDecision.AbortedForDownload, decision);
    }

    [Fact]
    public void NavigationCompletedConnectionAbortedThenDownloadWithinGraceWindow_CancelsPendingFailureAndRecovers()
    {
        using var tracker = new DownloadNavigationTracker();
        tracker.BeginNavigation(1);

        var decision = tracker.EvaluateNavigationFailure(
            generation: 1,
            status: CoreWebView2WebErrorStatus.ConnectionAborted,
            httpStatusCode: 0,
            hasPendingHttpsFallback: false);
        Assert.Equal(DownloadNavigationFailureDecision.Defer, decision);

        var token = tracker.BeginPendingFailure(1);
        Assert.False(token.IsCancellationRequested);

        bool shouldRecoverPane = tracker.MarkDownloadStarting();
        Assert.True(shouldRecoverPane);
        Assert.True(token.IsCancellationRequested);
        Assert.False(tracker.TryConsumePendingFailure(1));
    }

    [Fact]
    public void LateDownloadStartingAfterErrorShown_RequestsRetroactiveRecovery()
    {
        using var tracker = new DownloadNavigationTracker();
        tracker.BeginNavigation(2);

        var decision = tracker.EvaluateNavigationFailure(
            generation: 2,
            status: CoreWebView2WebErrorStatus.ConnectionAborted,
            httpStatusCode: 0,
            hasPendingHttpsFallback: false);
        Assert.Equal(DownloadNavigationFailureDecision.Defer, decision);

        _ = tracker.BeginPendingFailure(2);
        Assert.True(tracker.TryConsumePendingFailure(2));

        tracker.MarkErrorShown(2, CoreWebView2WebErrorStatus.ConnectionAborted);

        bool shouldRecoverPane = tracker.MarkDownloadStarting();
        Assert.True(shouldRecoverPane);

        // Second download check shouldn't re-trigger recovery after it was already cleared.
        Assert.False(tracker.MarkDownloadStarting());
    }

    [Fact]
    public void ConnectionAbortedWithoutDownload_ConsumesPendingFailureNormally()
    {
        using var tracker = new DownloadNavigationTracker();
        tracker.BeginNavigation(3);

        var decision = tracker.EvaluateNavigationFailure(
            generation: 3,
            status: CoreWebView2WebErrorStatus.ConnectionAborted,
            httpStatusCode: 0,
            hasPendingHttpsFallback: false);
        Assert.Equal(DownloadNavigationFailureDecision.Defer, decision);

        var token = tracker.BeginPendingFailure(3);
        Assert.False(token.IsCancellationRequested);
        Assert.True(tracker.TryConsumePendingFailure(3));
        Assert.False(tracker.TryConsumePendingFailure(3));
    }

    [Fact]
    public void NewNavigationOrReset_CancelsPriorPendingFailureAndClearsDownloadClaim()
    {
        using var tracker = new DownloadNavigationTracker();
        tracker.BeginNavigation(10);
        var token = tracker.BeginPendingFailure(10);

        tracker.BeginNavigation(11);

        Assert.True(token.IsCancellationRequested);
        Assert.False(tracker.TryConsumePendingFailure(10));
        Assert.False(tracker.IsDownloadClaimedForActiveGeneration);

        tracker.MarkDownloadStarting();
        Assert.True(tracker.IsDownloadClaimedForActiveGeneration);

        tracker.Reset();
        Assert.False(tracker.IsDownloadClaimedForActiveGeneration);
    }

    [Fact]
    public void NonDownloadNetworkErrorsAndHttpsFallback_AreHandledCorrectly()
    {
        using var tracker = new DownloadNavigationTracker();
        tracker.BeginNavigation(4);

        Assert.Equal(
            DownloadNavigationFailureDecision.ShowImmediately,
            tracker.EvaluateNavigationFailure(4, CoreWebView2WebErrorStatus.HostNameNotResolved, 0, hasPendingHttpsFallback: false));

        Assert.Equal(
            DownloadNavigationFailureDecision.Suppress,
            tracker.EvaluateNavigationFailure(4, CoreWebView2WebErrorStatus.OperationCanceled, 0, hasPendingHttpsFallback: false));

        Assert.Equal(
            DownloadNavigationFailureDecision.Suppress,
            tracker.EvaluateNavigationFailure(4, CoreWebView2WebErrorStatus.ConnectionAborted, 200, hasPendingHttpsFallback: false));

        Assert.Equal(
            DownloadNavigationFailureDecision.Defer,
            tracker.EvaluateNavigationFailure(4, CoreWebView2WebErrorStatus.ConnectionAborted, 0, hasPendingHttpsFallback: true));
    }

    [Fact]
    public void LateDownloadStarting_DoesNotClearNonAbortErrors()
    {
        using var tracker = new DownloadNavigationTracker();
        tracker.BeginNavigation(5);

        tracker.MarkErrorShown(5, CoreWebView2WebErrorStatus.HostNameNotResolved);
        Assert.False(tracker.MarkDownloadStarting());
    }
}

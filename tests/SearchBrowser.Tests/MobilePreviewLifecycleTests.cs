using Xer.Mobile.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class MobilePreviewLifecycleTests
{
    [Fact]
    public void MemoryPressureRejectsPendingEncodesButAllowsFreshCaptures()
    {
        var cache = new MobilePreviewCache(1024);
        cache.Begin("normal", 1);
        var pendingGeneration = cache.Generation;
        Assert.True(cache.Put("normal", 1, [1], 4, pendingGeneration));
        cache.ClearImages();
        Assert.Null(cache.Get("normal", 1));
        Assert.False(cache.Put("normal", 1, [2], 4, pendingGeneration));
        Assert.True(cache.Put("normal", 1, [3], 4, cache.Generation));
        Assert.Equal(new byte[] { 3 }, cache.Get("normal", 1));
    }

    [Fact]
    public void ClosedOrNavigatedTabsNeverAcceptPendingCapture()
    {
        var cache = new MobilePreviewCache();
        cache.Begin("tab", 1);
        var generation = cache.Generation;
        cache.Begin("tab", 2);
        Assert.False(cache.Put("tab", 1, [1], 4, generation));
        cache.Remove("tab");
        Assert.False(cache.Put("tab", 2, [2], 4, generation));
        cache.Begin("tab", 3);
        cache.Clear();
        cache.Begin("tab", 3);
        Assert.False(cache.Put("tab", 3, [3], 4, generation));
    }
}

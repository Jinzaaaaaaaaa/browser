using SearchBrowser.Models;
using System.IO;
using Xer.Mobile.Services;
using Xunit;

namespace SearchBrowser.Tests;

public sealed class MobileBrowsingTests
{
    [Fact]
    public void TabSearchKeepsOrderAndNeverCrossesPrivacyBoundary()
    {
        var a = new BrowserTab { Id = "a", SpaceId = "one", Title = "same", Url = "https://a.test" };
        var b = new BrowserTab { Id = "b", SpaceId = "two", Title = "same", Url = "https://b.test" };
        var p = new BrowserTab { Id = "p", SpaceId = "one", Title = "same" };
        var tabs = new[] { a, b, p };
        Assert.Equal(new[] { "a" }, MobileTabQuery.Filter(tabs, id => id == "p", false, "one", false, "SAME").Select(t => t.Id));
        Assert.Equal(new[] { "a", "b" }, MobileTabQuery.Filter(tabs, id => id == "p", false, "one", true, "same").Select(t => t.Id));
        Assert.Equal(new[] { "p" }, MobileTabQuery.Filter(tabs, id => id == "p", true, "two", true, "same").Select(t => t.Id));
    }

    [Fact]
    public void CurrentSpaceSearchScopesBothModesByStableIdAndKeepsOrder()
    {
        var tabs = Enumerable.Range(0, 6).Select(i => new BrowserTab
        {
            Id = $"tab-{i}", SpaceId = i < 3 ? "personal-id" : "work-id",
            Title = i == 4 ? "Work only" : "Shared", Url = $"https://site.test/{i}"
        }).ToArray();
        bool IsPrivate(string id) => id == "tab-2" || id == "tab-5";
        Assert.Equal(new[] { "tab-0", "tab-1" }, MobileTabQuery.Filter(tabs, IsPrivate, false, "personal-id", false, "").Select(t => t.Id));
        Assert.Empty(MobileTabQuery.Filter(tabs, IsPrivate, false, "personal-id", false, "WORK ONLY"));
        Assert.Equal("tab-2", Assert.Single(MobileTabQuery.Filter(tabs, IsPrivate, true, "personal-id", false, "shared")).Id);
        Assert.Equal("tab-5", Assert.Single(MobileTabQuery.Filter(tabs, IsPrivate, true, "work-id", false, "SITE.TEST/5")).Id);
        Assert.Empty(MobileTabQuery.Filter(tabs, IsPrivate, false, "custom-restored-id", false, ""));
    }

    [Fact]
    public void SpaceCountsAndCustomIdentitySurviveRenameAndSessionRestore()
    {
        var session = new SessionState { ActiveSpaceId = "custom-id" };
        foreach (var (id, count) in new[] { ("personal-id", 3), ("work-id", 2), ("custom-id", 1) })
        {
            var space = new Space { Id = id, Name = id };
            for (int i = 0; i < count; i++) space.Tabs.Add(new BrowserTab { Id = $"{id}-{i}", SpaceId = id });
            session.Spaces.Add(space);
        }
        session.Spaces[2].Name = "Renamed custom Space";
        var restored = System.Text.Json.JsonSerializer.Deserialize<SessionState>(System.Text.Json.JsonSerializer.Serialize(session))!;
        var tabs = restored.Spaces.SelectMany(s => s.Tabs).ToArray();
        Assert.Equal(3, MobileTabQuery.Filter(tabs, _ => false, false, "personal-id", false, "").Count());
        Assert.Equal(2, MobileTabQuery.Filter(tabs, _ => false, false, "work-id", false, "").Count());
        Assert.Equal("custom-id-0", Assert.Single(MobileTabQuery.Filter(tabs, _ => false, false, restored.ActiveSpaceId, false, "")).Id);
    }

    [Fact]
    public void NavigationRejectsStaleFailedPrivateAndRestoredCallbacksButAllowsRevisits()
    {
        var policy = new MobileNavigationLedger();
        var old = policy.Begin("tab", "https://first.test", false);
        var current = policy.Begin("tab", "https://final.test", false);
        Assert.Null(policy.Commit("tab", old, "https://first.test", false));
        var visit = policy.Commit("tab", current, "https://final.test", false);
        Assert.NotNull(visit);
        Assert.Equal(visit, policy.Commit("tab", current, "https://final.test", false));
        policy.Fail("tab", current);
        Assert.Null(policy.Commit("tab", current, "https://final.test", false));
        var restore = policy.Begin("tab", "https://restore.test", true);
        Assert.Null(policy.Commit("tab", restore, "https://restore.test", false));
        var revisit = policy.Begin("tab", "https://final.test", false);
        Assert.Null(policy.Commit("tab", revisit, "https://final.test", true));
        Assert.NotEqual(visit, policy.Commit("tab", revisit, "https://final.test", false));
        Assert.Null(policy.Commit("tab", revisit, "search://newtab", false));
        policy.Remove("tab");
        Assert.Null(policy.Commit("tab", revisit, "https://final.test", false));
    }

    [Fact]
    public void PreviewCacheRejectsOldRevisionsAndEvictsLeastRecentlyUsedDecodedCost()
    {
        var cache = new MobilePreviewCache(30);
        cache.Begin("a", 1);
        Assert.True(cache.Put("a", 1, [1, 2], 10));
        cache.Begin("b", 1);
        Assert.True(cache.Put("b", 1, [3], 10));
        Assert.NotNull(cache.Get("a", 1));
        cache.Begin("c", 1);
        Assert.True(cache.Put("c", 1, [4], 10));
        Assert.Null(cache.Get("b", 1));
        Assert.InRange(cache.BytesUsed, 0, 30);
        cache.Begin("a", 2);
        Assert.Null(cache.Get("a", 1));
        Assert.False(cache.Put("a", 1, [5], 1));
        cache.Remove("a");
        Assert.False(cache.Put("a", 2, [5], 1));
    }

    [Fact]
    public async Task HistoryPersistsStableIdsPagesAndDeletesOnlyRequestedVisits()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "history.json");
            var repo = new MobileHistoryRepository(path);
            var now = DateTime.UtcNow;
            await repo.UpsertAsync(new HistoryEntry { Id = "old", Url = "https://same.test", Title = "old", VisitedUtc = now.AddDays(-8) });
            await repo.UpsertAsync(new HistoryEntry { Id = "new", Url = "https://same.test", Title = "new", VisitedUtc = now });
            await repo.UpsertAsync(new HistoryEntry { Id = "new", Url = "https://same.test", Title = "Resolved title", VisitedUtc = now }, updateOnly: true);
            repo = new MobileHistoryRepository(path);
            var page = await repo.QueryAsync("RESOLVED", 0, 50);
            Assert.Equal("new", Assert.Single(page.Items).Id);
            Assert.Equal(1, page.Total);
            Assert.Equal("new", Assert.Single((await repo.QueryAsync("same.test", 0, 1)).Items).Id);
            Assert.Equal("old", Assert.Single((await repo.QueryAsync("", 1, 1)).Items).Id);
            Assert.Equal(1, await repo.DeleteAsync(id: "new"));
            await repo.UpsertAsync(new HistoryEntry { Id = "new", Url = "https://same.test" }, updateOnly: true);
            Assert.Equal("old", Assert.Single((await repo.QueryAsync("", 0, 50)).Items).Id);
            Assert.Equal(0, await repo.DeleteAsync(sinceUtc: now.AddDays(-7)));
            Assert.Equal(1, await repo.DeleteAsync());
            Assert.Empty((await new MobileHistoryRepository(path).QueryAsync("", 0, 50)).Items);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task CorruptHistoryIsAnErrorAndMustNotBeOverwritten()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "broken");
            var repo = new MobileHistoryRepository(path);
            await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => repo.QueryAsync("", 0, 50));
            await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => repo.UpsertAsync(new HistoryEntry()));
            Assert.Equal("broken", await File.ReadAllTextAsync(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LocalDateGroupingUsesCalendarDates()
    {
        var now = new DateTime(2026, 12, 4, 0, 5, 0);
        Assert.StartsWith("Today", MobileHistoryRepository.DateHeading(now, now));
        Assert.StartsWith("Yesterday", MobileHistoryRepository.DateHeading(now.AddMinutes(-10), now));
        Assert.DoesNotContain("Yesterday", MobileHistoryRepository.DateHeading(now.AddDays(-2), now));
    }

    [Fact]
    public void PrivateSnapshotRestoresLastNormalSelectionAndKeepsRealOrder()
    {
        var space = new Space { Id = "work", ActiveTabId = "secret" };
        space.Tabs.Add(new BrowserTab { Id = "first", SpaceId = "work" });
        space.Tabs.Add(new BrowserTab { Id = "last-normal", SpaceId = "work" });
        space.Tabs.Add(new BrowserTab { Id = "secret", SpaceId = "work", Url = "https://private.test" });
        var session = new SessionState { ActiveSpaceId = "work" };
        session.Spaces.Add(space);
        var saved = SessionPrivacySnapshot.Create(session, new HashSet<string> { "secret" }, new Dictionary<string, string> { ["work"] = "last-normal" });
        Assert.Equal("last-normal", saved.Spaces[0].ActiveTabId);
        Assert.Equal(new[] { "first", "last-normal" }, saved.Spaces[0].Tabs.Select(t => t.Id));
        Assert.Equal("secret", space.ActiveTabId);
    }

    [Fact]
    public async Task FailedDeleteKeepsThePersistedAndQueryableVisits()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "[]");
            var repo = new MobileHistoryRepository(path);
            await repo.UpsertAsync(new HistoryEntry { Id = "kept", Url = "https://kept.test" });
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.DeleteAsync(id: "kept"));
            Assert.Equal("kept", Assert.Single((await repo.QueryAsync("", 0, 50)).Items).Id);
            Assert.Equal("kept", Assert.Single((await new MobileHistoryRepository(path).QueryAsync("", 0, 50)).Items).Id);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SameDocumentChangesKeepVisitIdentityButReloadAndRedirectFinalGetNewIdentity()
    {
        var ledger = new MobileNavigationLedger();
        var first = ledger.Begin("a", "https://a.test", false);
        var id = ledger.Commit("a", first, "https://a.test", false);
        Assert.Equal(id, ledger.Commit("a", first, "https://a.test#section", false));
        Assert.Equal(id, ledger.CommittedVisitId("a"));
        var reload = ledger.Begin("a", "https://a.test#section", false);
        Assert.Null(ledger.CommittedVisitId("a"));
        Assert.NotEqual(id, ledger.Commit("a", reload, "https://a.test#section", false));
        var provisional = ledger.Begin("b", "https://redirect.test", false);
        var final = ledger.Begin("b", "https://final.test", false);
        Assert.Null(ledger.Commit("b", provisional, "https://redirect.test", false));
        Assert.NotNull(ledger.Commit("b", final, "https://final.test", false));
        Assert.Null(ledger.Commit("b", final, "https://user:password@final.test", false));
    }

    [Fact]
    public void RedirectCommitAcceptsFinalFinishAndRejectsLateProvisionalOrOlderNavigation()
    {
        var ledger = new MobileNavigationLedger();
        var revision = ledger.Begin("tab", "https://redirect.test/start", false);
        ledger.MarkDocumentCommitted("tab", revision, "https://final.test/article");
        Assert.True(ledger.CanFinish("tab", revision, "https://final.test/article", "https://final.test/article"));
        Assert.False(ledger.CanFinish("tab", revision, "https://redirect.test/start", "https://final.test/article"));
        var next = ledger.Begin("tab", "https://next.test", false);
        ledger.MarkDocumentCommitted("tab", revision, "https://final.test/article");
        Assert.False(ledger.CanFinish("tab", revision, "https://final.test/article", "https://final.test/article"));
        Assert.True(ledger.CanFinish("tab", next, "https://next.test", "https://next.test"));
    }

    [Theory]
    [InlineData("https://page.test/article", "https://page.test/article", true)]
    [InlineData("https://image.test/pixel", "https://page.test/article", false)]
    [InlineData("https://page.test/frame", "https://page.test/article", false)]
    [InlineData(null, "https://page.test/article", false)]
    public void SslFailuresOnlyInvalidateMatchingMainFrame(string? errorUrl, string? mainUrl, bool expected)
    {
        Assert.Equal(expected, MobileNavigationLedger.IsMainFrameSslFailure(errorUrl, mainUrl));
    }

    [Fact]
    public void ClearingImagesAllowsCurrentTabRecaptureButCannotResurrectClosedTabs()
    {
        var cache = new MobilePreviewCache(100);
        cache.Begin("tab", 3); cache.Put("tab", 3, [1], 4);
        cache.Begin("icon:old.test", 0); cache.Put("icon:old.test", 0, [2], 4);
        cache.ClearImages();
        Assert.Equal(0, cache.BytesUsed);
        Assert.Null(cache.Get("tab", 3));
        Assert.True(cache.Put("tab", 3, [3], 4));
        Assert.False(cache.Put("icon:old.test", 0, [4], 4));
        cache.Remove("tab");
        Assert.False(cache.Put("tab", 3, [5], 4));
    }

    [Fact]
    public void EvictedFaviconRegistrationDoesNotOutliveItsCacheEntry()
    {
        var cache = new MobilePreviewCache(10);
        cache.Begin("icon:old.test", 0); cache.Put("icon:old.test", 0, [1], 5);
        cache.Begin("tab", 2); cache.Put("tab", 2, [2], 5);
        Assert.Null(cache.Get("icon:old.test", 0));
        Assert.False(cache.Put("icon:old.test", 0, [3], 1));
        Assert.NotNull(cache.Get("tab", 2));
    }

    [Theory]
    [InlineData(1080, 1920, false, 240, 300)]
    [InlineData(1080, 1920, true, 160, 200)]
    [InlineData(100, 80, true, 100, 80)]
    [InlineData(0, 100, false, 0, 0)]
    public void PreviewTargetShrinksForLowRamAndNeverExceedsViewport(int viewportWidth, int viewportHeight, bool lowRam, int expectedWidth, int expectedHeight)
    {
        Assert.Equal((expectedWidth, expectedHeight), MobilePreviewSize.ForViewport(viewportWidth, viewportHeight, lowRam));
    }
}

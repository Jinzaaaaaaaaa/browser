using SearchBrowser.Models;

namespace Xer.Mobile.Services;

public static class SessionPrivacySnapshot
{
    public static SessionState Create(SessionState session, ISet<string> privateTabIds, IReadOnlyDictionary<string, string>? normalSelection = null)
    {
        var snapshot = new SessionState
        {
            ActiveSpaceId = session.ActiveSpaceId,
            TotalAdsBlocked = session.TotalAdsBlocked,
            WindowWidth = session.WindowWidth,
            WindowHeight = session.WindowHeight
        };
        foreach (var space in session.Spaces)
        {
            var copy = new Space
            {
                Id = space.Id,
                Name = space.Name,
                Icon = space.Icon,
                AccentHex = space.AccentHex,
                ProfileFolderName = space.ProfileFolderName,
                ActiveTabId = space.ActiveTabId,
                IsActive = space.IsActive,
                ProxyServer = space.ProxyServer
            };
            foreach (var f in space.Folders)
                copy.Folders.Add(f);
            foreach (var t in space.Tabs)
            {
                if (!privateTabIds.Contains(t.Id))
                {
                    copy.Tabs.Add(new BrowserTab
                    {
                        Id = t.Id,
                        Title = t.Title,
                        Url = t.Url,
                        DisplayHost = t.DisplayHost,
                        Monogram = t.Monogram,
                        FaviconUrl = t.FaviconUrl,
                        IsPinned = t.IsPinned,
                        FolderId = t.FolderId,
                        SpaceId = t.SpaceId,
                        IsMuted = t.IsMuted,
                        ZoomFactor = t.ZoomFactor,
                        LastActiveUtc = t.LastActiveUtc
                    });
                }
            }
            if (!copy.Tabs.Any(t => t.Id == copy.ActiveTabId))
                copy.ActiveTabId = normalSelection != null && normalSelection.TryGetValue(copy.Id, out var selected) && copy.Tabs.Any(t => t.Id == selected)
                    ? selected : copy.Tabs.FirstOrDefault()?.Id ?? string.Empty;
            snapshot.Spaces.Add(copy);
        }
        return snapshot;
    }
}

namespace SearchBrowser.Models;

public sealed class DesktopToolbarPreferences
{
    public int Version { get; set; } = 1;
    public List<string> Order { get; set; } = [];
    public List<string> Hidden { get; set; } = [];
}

public sealed record DesktopToolbarCommand(string Id, string Name, string Icon, bool CanHide = true);

public static class DesktopToolbarPolicy
{
    public static IReadOnlyList<DesktopToolbarCommand> Commands { get; } = Array.AsReadOnly(new[]
    {
        new DesktopToolbarCommand("bookmark", "Bookmark this page", "\uE734"),
        new DesktopToolbarCommand("shield", "Ad and tracker shield (always visible)", "\uE73E", false),
        new DesktopToolbarCommand("split", "Split view", "\uE737"),
        new DesktopToolbarCommand("reader", "Reading mode", "\uE736"),
        new DesktopToolbarCommand("extensions", "Extensions", "\uEA86"),
        new DesktopToolbarCommand("downloads", "Downloads", "\uE896"),
        new DesktopToolbarCommand("spaces", "Active Space", "\uE8F1")
    });

    public static DesktopToolbarPreferences Normalize(DesktopToolbarPreferences? value)
    {
        var result = new DesktopToolbarPreferences();
        if (value?.Version == 1)
        {
            foreach (var id in value.Order ?? [])
                if (Commands.Any(c => c.Id == id) && !result.Order.Contains(id)) result.Order.Add(id);
            foreach (var id in value.Hidden ?? [])
                if (Commands.Any(c => c.Id == id && c.CanHide) && !result.Hidden.Contains(id)) result.Hidden.Add(id);
        }
        foreach (var command in Commands)
            if (!result.Order.Contains(command.Id)) result.Order.Add(command.Id);
        return result;
    }
}

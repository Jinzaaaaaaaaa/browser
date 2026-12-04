using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace SearchBrowser.Models;

/// <summary>
/// A collapsible folder for organizing pinned tabs inside a Space.
/// </summary>
public sealed class TabFolder : ObservableObject
{
    private string _id = Guid.NewGuid().ToString("N");
    private string _name = "Folder";
    private bool _isExpanded = true;
    private string _colorHex = "#A1A1AA";

    public string Id
    {
        get => _id;
        set => SetProperty(ref _id, value);
    }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, string.IsNullOrWhiteSpace(value) ? "Folder" : value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    public string ColorHex
    {
        get => _colorHex;
        set => SetProperty(ref _colorHex, value);
    }

    [JsonIgnore]
    public ObservableCollection<BrowserTab> Tabs { get; } = [];
}

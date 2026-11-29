using System.Text.Json.Serialization;
using System.Windows.Media;

namespace SearchBrowser.Models;

public sealed class BookmarkItem : ObservableObject
{
    private string _id = Guid.NewGuid().ToString("N")[..12];
    private string _title = string.Empty;
    private string _url = string.Empty;
    private string _folder = "Bookmarks Bar";
    private DateTime _createdUtc = DateTime.UtcNow;
    private ImageSource? _faviconImage;

    public string Id
    {
        get => _id;
        set => SetProperty(ref _id, value);
    }

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public string Url
    {
        get => _url;
        set => SetProperty(ref _url, value);
    }

    public string Folder
    {
        get => _folder;
        set => SetProperty(ref _folder, value);
    }

    public DateTime CreatedUtc
    {
        get => _createdUtc;
        set => SetProperty(ref _createdUtc, value);
    }

    [JsonIgnore]
    public ImageSource? FaviconImage
    {
        get => _faviconImage;
        set
        {
            if (SetProperty(ref _faviconImage, value))
            {
                OnPropertyChanged(nameof(HasFavicon));
            }
        }
    }

    [JsonIgnore]
    public bool HasFavicon => _faviconImage != null;

    public string DisplayHost => SearchBrowser.Services.SearchEngineService.GetDisplayHost(Url);
    public string Monogram => SearchBrowser.Services.SearchEngineService.GetMonogram(Title, Url);
}

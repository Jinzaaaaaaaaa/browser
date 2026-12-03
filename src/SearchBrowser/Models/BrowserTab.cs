using System.Text.Json.Serialization;
using System.Windows.Media;

namespace SearchBrowser.Models;

/// <summary>
/// Represents a single browser tab within a Space.
/// </summary>
public sealed class BrowserTab : ObservableObject
{
    private string _id = Guid.NewGuid().ToString("N");
    private string _title = "New Tab";
    private string _url = "search://newtab";
    private string _displayHost = "New Tab";
    private string _monogram = "X";
    private string? _faviconUrl;
    private bool _isPinned;
    private string? _folderId;
    private string _spaceId = string.Empty;
    private bool _isMuted;
    private double _zoomFactor = 1.0;
    private DateTime _lastActiveUtc = DateTime.UtcNow;

    // Runtime-only state
    private bool _isLoading;
    private bool _canGoBack;
    private bool _canGoForward;
    private bool _isPlayingAudio;
    private bool _isReadingMode;
    private int _blockedCount;
    private int _adsBlockedCount;
    private int _trackersBlockedCount;
    private SiteShieldMode _activeShieldMode = SiteShieldMode.Standard;
    private SiteShieldMode? _suggestedRecoveryMode;
    private string? _breakageSummary;
    private bool _isStateSensitive;
    private ImageSource? _faviconImage;
    private ImageSource? _previewImage;
    private bool _isActive;
    private bool _isInSplitView;
    private bool _isSleeping;

    public string Id
    {
        get => _id;
        set => SetProperty(ref _id, value);
    }

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, string.IsNullOrWhiteSpace(value) ? "New Tab" : value);
    }

    public string Url
    {
        get => _url;
        set
        {
            if (SetProperty(ref _url, value))
            {
                OnPropertyChanged(nameof(IsNewTabPage));
            }
        }
    }

    public string DisplayHost
    {
        get => _displayHost;
        set
        {
            if (SetProperty(ref _displayHost, value))
                OnPropertyChanged(nameof(PreviewStatusLabel));
        }
    }

    public string Monogram
    {
        get => _monogram;
        set => SetProperty(ref _monogram, string.IsNullOrWhiteSpace(value) ? "X" : value);
    }

    public string? FaviconUrl
    {
        get => _faviconUrl;
        set => SetProperty(ref _faviconUrl, value);
    }

    public bool IsPinned
    {
        get => _isPinned;
        set => SetProperty(ref _isPinned, value);
    }

    public string? FolderId
    {
        get => _folderId;
        set => SetProperty(ref _folderId, value);
    }

    public string SpaceId
    {
        get => _spaceId;
        set => SetProperty(ref _spaceId, value);
    }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (SetProperty(ref _isMuted, value))
                OnPropertyChanged(nameof(PreviewStatusLabel));
        }
    }

    public double ZoomFactor
    {
        get => _zoomFactor;
        set => SetProperty(ref _zoomFactor, Math.Clamp(value, 0.25, 5.0));
    }

    public DateTime LastActiveUtc
    {
        get => _lastActiveUtc;
        set => SetProperty(ref _lastActiveUtc, value);
    }

    [JsonIgnore]
    public bool IsNewTabPage => string.Equals(Url, "search://newtab", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsLoading
    {
        get => _isLoading;
        set => SetProperty(ref _isLoading, value);
    }

    [JsonIgnore]
    public bool CanGoBack
    {
        get => _canGoBack;
        set => SetProperty(ref _canGoBack, value);
    }

    [JsonIgnore]
    public bool CanGoForward
    {
        get => _canGoForward;
        set => SetProperty(ref _canGoForward, value);
    }

    [JsonIgnore]
    public bool IsPlayingAudio
    {
        get => _isPlayingAudio;
        set
        {
            if (SetProperty(ref _isPlayingAudio, value))
                OnPropertyChanged(nameof(PreviewStatusLabel));
        }
    }

    [JsonIgnore]
    public bool IsReadingMode
    {
        get => _isReadingMode;
        set => SetProperty(ref _isReadingMode, value);
    }

    [JsonIgnore]
    public int BlockedCount
    {
        get => _blockedCount;
        set => SetProperty(ref _blockedCount, value);
    }

    [JsonIgnore]
    public int AdsBlockedCount
    {
        get => _adsBlockedCount;
        set => SetProperty(ref _adsBlockedCount, value);
    }

    [JsonIgnore]
    public int TrackersBlockedCount
    {
        get => _trackersBlockedCount;
        set => SetProperty(ref _trackersBlockedCount, value);
    }

    [JsonIgnore]
    public SiteShieldMode ActiveShieldMode
    {
        get => _activeShieldMode;
        set => SetProperty(ref _activeShieldMode, value);
    }

    [JsonIgnore]
    public SiteShieldMode? SuggestedRecoveryMode
    {
        get => _suggestedRecoveryMode;
        set => SetProperty(ref _suggestedRecoveryMode, value);
    }

    [JsonIgnore]
    public string? BreakageSummary
    {
        get => _breakageSummary;
        set => SetProperty(ref _breakageSummary, value);
    }

    [JsonIgnore]
    public bool IsStateSensitive
    {
        get => _isStateSensitive;
        set => SetProperty(ref _isStateSensitive, value);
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

    [JsonIgnore]
    public ImageSource? PreviewImage
    {
        get => _previewImage;
        set
        {
            if (SetProperty(ref _previewImage, value))
                OnPropertyChanged(nameof(HasPreviewImage));
        }
    }

    [JsonIgnore]
    public bool HasPreviewImage => _previewImage != null;

    [JsonIgnore]
    public string PreviewStatusLabel
    {
        get
        {
            if (IsSleeping) return "Sleeping · RAM saved";
            if (IsMuted) return "Muted";
            if (IsPlayingAudio) return "Playing audio";
            if (IsInSplitView) return "In Split View";
            return DisplayHost;
        }
    }

    [JsonIgnore]
    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    [JsonIgnore]
    public bool IsInSplitView
    {
        get => _isInSplitView;
        set
        {
            if (SetProperty(ref _isInSplitView, value))
                OnPropertyChanged(nameof(PreviewStatusLabel));
        }
    }

    [JsonIgnore]
    public bool IsSleeping
    {
        get => _isSleeping;
        set
        {
            if (SetProperty(ref _isSleeping, value))
                OnPropertyChanged(nameof(PreviewStatusLabel));
        }
    }
}

namespace SearchBrowser.Models;

/// <summary>
/// A subscribable Adblock Plus / hosts-format filter list (e.g., EasyList, EasyPrivacy).
/// </summary>
public sealed class FilterListSubscription : ObservableObject
{
    private string _id = Guid.NewGuid().ToString("N");
    private string _name = string.Empty;
    private string _url = string.Empty;
    private string _fileName = string.Empty;
    private bool _enabled = true;
    private int _ruleCount;
    private DateTime? _lastUpdatedUtc;

    public string Id
    {
        get => _id;
        set => SetProperty(ref _id, value);
    }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string Url
    {
        get => _url;
        set => SetProperty(ref _url, value);
    }

    public string FileName
    {
        get => _fileName;
        set => SetProperty(ref _fileName, value);
    }

    public bool Enabled
    {
        get => _enabled;
        set => SetProperty(ref _enabled, value);
    }

    public int RuleCount
    {
        get => _ruleCount;
        set => SetProperty(ref _ruleCount, value);
    }

    public DateTime? LastUpdatedUtc
    {
        get => _lastUpdatedUtc;
        set => SetProperty(ref _lastUpdatedUtc, value);
    }
}

namespace SearchBrowser.Models;

/// <summary>
/// A quick site-search bang triggered via @keyword or !keyword in the command bar or New Tab page.
/// </summary>
public sealed class SiteSearchBang
{
    public string Keyword { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string UrlTemplate { get; set; } = string.Empty;
}

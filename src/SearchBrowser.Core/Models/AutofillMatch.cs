namespace SearchBrowser.Models;

public sealed record AutofillMatch(
    string CompletionText,
    string DisplayTitle,
    string Subtitle,
    string TargetUrl,
    bool IsSearchQuery,
    bool FromHistory = false
);

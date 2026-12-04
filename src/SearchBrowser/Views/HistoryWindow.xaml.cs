using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SearchBrowser.Helpers;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.Views;

public sealed record HistoryVisitRow(HistoryEntry Entry, string Heading, string Title, string Host, string Time, string LocalTimestamp, ImageSource? Icon);

public partial class HistoryWindow : Window
{
    private readonly App _app;
    private CancellationTokenSource? _search;
    private bool _closed;
    public event EventHandler<string>? OpenUrlRequested;

    public HistoryWindow(App app, Window owner)
    {
        _app = app;
        InitializeComponent();
        DesktopSurfaceHost.Configure(this, "History");
        Owner = owner;
        _app.HistoryChanged += HistoryChanged;
        Loaded += (_, _) => { Win32WindowHelper.ApplyWindowChromeEffects(this, app.IsDarkTheme); SearchBox.Focus(); QueueSearch(false); };
        Closed += (_, _) => { _closed = true; _search?.Cancel(); _app.HistoryChanged -= HistoryChanged; };
    }

    private void HistoryChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() => QueueSearch(false));
    private void Search_TextChanged(object sender, TextChangedEventArgs e) { if (IsLoaded) QueueSearch(true); }
    private async void QueueSearch(bool debounce)
    {
        _search?.Cancel();
        var operation = new CancellationTokenSource();
        _search = operation;
        var token = operation.Token;
        var query = SearchBox.Text;
        ClearButton.IsEnabled = _app.History.Count > 0;
        RetryButton.Visibility = Visibility.Collapsed;
        if (_app.Storage.HistoryLoadFailed)
        {
            HistoryList.ItemsSource = null;
            StatusText.Text = "History could not be read from local storage. Your stored records have not been replaced.";
            RetryButton.Visibility = Visibility.Visible;
            ClearButton.IsEnabled = false;
            _search = null;
            operation.Dispose();
            return;
        }
        try
        {
            if (debounce) await Task.Delay(200, token);
            var snapshot = _app.History.Select(e => new HistoryEntry { Id = e.Id, Url = e.Url, Title = e.Title, SpaceId = e.SpaceId, VisitedUtc = e.VisitedUtc }).ToArray();
            StatusText.Text = "Loading history…";
            var zone = TimeZoneInfo.Local;
            var today = DateTime.Today;
            var rows = await Task.Run(() =>
            {
                var result = new List<HistoryVisitRow>();
                string previous = "";
                foreach (var entry in DesktopHistoryPolicy.Search(snapshot, query, token))
                {
                    token.ThrowIfCancellationRequested();
                    var heading = DesktopHistoryPolicy.DateGroup(entry.VisitedUtc, today, zone);
                    var utc = DesktopHistoryPolicy.KnownUtc(entry.VisitedUtc);
                    DateTime? local = utc is { } value ? TimeZoneInfo.ConvertTimeFromUtc(value, zone) : null;
                    string host = SearchEngineService.GetDisplayHost(entry.Url);
                    result.Add(new(entry, heading == previous ? "" : heading,
                        string.IsNullOrWhiteSpace(entry.Title) ? entry.Url : entry.Title, host,
                        local?.ToString("t") ?? "—", local?.ToString("f") ?? "Visit time unavailable",
                        _app.Favicons.TryGetCached(host)));
                    previous = heading;
                }
                return result;
            }, token);
            if (_closed || operation != _search || token.IsCancellationRequested) return;
            HistoryList.ItemsSource = rows;
            StatusText.Text = snapshot.Length == 0 ? "No history yet." : rows.Count == 0 ? "No matching visits." : $"{rows.Count:N0} visits";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            if (operation != _search || _closed) return;
            HistoryList.ItemsSource = null;
            StatusText.Text = "History could not be loaded. Retry to refresh local history.";
            RetryButton.Visibility = Visibility.Visible;
            _app.Storage.LogError("HistoryWindow.Search", ex);
        }
        finally { operation.Dispose(); if (operation == _search) _search = null; }
    }

    private void Open(HistoryVisitRow row)
    {
        if (!UrlPrivacyService.IsSafeTopLevelNavigationUrl(row.Entry.Url)) return;
        OpenUrlRequested?.Invoke(this, row.Entry.Url);
    }
    private void Open_Click(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { Tag: HistoryVisitRow row }) Open(row); }
    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: HistoryVisitRow row } button) return;
        var menu = new ContextMenu { PlacementTarget = button };
        var open = new MenuItem { Header = "Open in new tab" };
        open.IsEnabled = UrlPrivacyService.IsSafeTopLevelNavigationUrl(row.Entry.Url);
        open.Click += (_, _) => Open(row);
        var copy = new MenuItem { Header = "Copy link" };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(row.Entry.Url); }
            catch (System.Runtime.InteropServices.ExternalException) { StatusText.Text = "Clipboard unavailable. Try again."; }
        };
        var remove = new MenuItem { Header = "Remove this visit" };
        remove.Click += (_, _) => Remove(row);
        menu.Items.Add(open); menu.Items.Add(copy); menu.Items.Add(remove);
        menu.IsOpen = true;
    }
    private void Remove_Click(object sender, RoutedEventArgs e) { if (sender is FrameworkElement { Tag: HistoryVisitRow row }) Remove(row); }
    private void Remove(HistoryVisitRow row)
    {
        try
        {
            if (_app.RemoveHistoryVisit(row.Entry.Id)) { QueueSearch(false); StatusText.Text = "Visit removed."; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { StatusText.Text = "The visit could not be removed. Retry."; _app.Storage.LogError("HistoryWindow.Remove", ex); }
    }
    private void Clear_Click(object sender, RoutedEventArgs e) => ClearPanel.Visibility = ClearPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    private void ConfirmClear_Click(object sender, RoutedEventArgs e)
    {
        TimeSpan? range = RangeSelector.SelectedIndex switch { 0 => TimeSpan.FromHours(1), 1 => TimeSpan.FromHours(24), 2 => TimeSpan.FromDays(7), _ => null };
        var label = (RangeSelector.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All time";
        if (!SearchDialogWindow.Confirm(this, "Delete history?", $"Delete visits from {label.ToLowerInvariant()}? Cookies, passwords, bookmarks and downloaded files will remain.", "Delete history", isWarning: true)) return;
        try { _app.ClearHistoryRange(range); ClearPanel.Visibility = Visibility.Collapsed; QueueSearch(false); StatusText.Text = "History deleted."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { StatusText.Text = "History could not be deleted. Retry."; _app.Storage.LogError("HistoryWindow.Clear", ex); }
    }
    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        _app.RetryHistoryLoad();
        QueueSearch(false);
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !DesktopDownloadActions.IsFileDragActive) { Close(); e.Handled = true; }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
    }
}

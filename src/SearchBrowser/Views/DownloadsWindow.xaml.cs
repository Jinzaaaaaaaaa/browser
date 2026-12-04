using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.Views;

public partial class DownloadsWindow : Window
{
    private readonly App _app;
    private readonly ICollectionView _view;
    private readonly HashSet<DownloadItem> _observed = [];
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _dirty;

    public DownloadsWindow(App app)
    {
        _app = app;
        InitializeComponent();
        _view = new CollectionViewSource { Source = app.Downloads }.View;
        _view.Filter = Matches;
        Rows.ItemsSource = _view;
        _app.Downloads.CollectionChanged += CollectionChanged;
        Observe();
        _refresh.Tick += (_, _) => { if (_dirty) Refresh(); };
        _refresh.Start();
        Closed += (_, _) =>
        {
            _refresh.Stop();
            _app.Downloads.CollectionChanged -= CollectionChanged;
            foreach (var item in _observed) item.PropertyChanged -= ItemChanged;
            _observed.Clear();
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        Refresh();
    }

    private void Observe()
    {
        foreach (var item in _observed.Where(item => !_app.Downloads.Contains(item)).ToArray())
        { item.PropertyChanged -= ItemChanged; _observed.Remove(item); }
        foreach (var item in _app.Downloads)
            if (_observed.Add(item)) item.PropertyChanged += ItemChanged;
    }
    private void CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) { Observe(); _dirty = true; }
    private void ItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DownloadItem.State) or nameof(DownloadItem.FileName) or nameof(DownloadItem.Url) or nameof(DownloadItem.StartedUtc)) _dirty = true;
    }
    private bool Matches(object record)
    {
        if (record is not DownloadItem item) return false;
        var query = Search.Text.Trim();
        if (query.Length > 0 && !item.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) && !item.Url.Contains(query, StringComparison.OrdinalIgnoreCase)) return false;
        return Filter.SelectedIndex switch
        {
            1 => item.State is DownloadState.InProgress or DownloadState.Paused,
            2 => item.State == DownloadState.Completed,
            3 => item.State is DownloadState.Interrupted or DownloadState.Cancelled,
            _ => true
        };
    }
    private void Filter_Changed(object sender, RoutedEventArgs e) { _dirty = true; }
    private void Refresh()
    {
        _dirty = false;
        using (_view.DeferRefresh())
        {
            _view.SortDescriptions.Clear();
            _view.SortDescriptions.Add(new SortDescription(nameof(DownloadItem.StartedUtc), Sort.SelectedIndex == 1 ? ListSortDirection.Ascending : ListSortDirection.Descending));
        }
        bool any = _view.Cast<object>().Any();
        Empty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        Empty.Text = _app.Downloads.Count == 0 ? "No downloads yet" : "No downloads match this search or filter";
        ClearButton.IsEnabled = _app.Downloads.Any(DesktopDownloadActions.IsFinishedRecord);
        Summary.Text = $"{_app.Downloads.Count(item => item.State is DownloadState.InProgress or DownloadState.Paused)} active · {_app.Downloads.Count} records. Clearing records keeps files.";
    }
    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (!SearchDialogWindow.Confirm(this, "Clear completed downloads?", "Remove completed and cancelled download records from the list? Downloaded files stay on disk. Active and interrupted transfers remain.", confirmLabel: "Clear records", cancelLabel: "Cancel")) return;
        foreach (var item in _app.Downloads.Where(DesktopDownloadActions.IsFinishedRecord).ToArray()) _app.Downloads.Remove(item);
        _app.SaveDownloads();
        Refresh();
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

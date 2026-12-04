using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using SearchBrowser.Helpers;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.Controls;

public partial class DownloadRow : UserControl
{
    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(nameof(Compact), typeof(bool), typeof(DownloadRow), new PropertyMetadata(false));
    public bool Compact { get => (bool)GetValue(CompactProperty); set => SetValue(CompactProperty, value); }
    public static readonly RoutedEvent DragStartedEvent = EventManager.RegisterRoutedEvent(nameof(DragStarted), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(DownloadRow));
    public static readonly RoutedEvent DragFinishedEvent = EventManager.RegisterRoutedEvent(nameof(DragFinished), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(DownloadRow));
    public event RoutedEventHandler DragStarted { add => AddHandler(DragStartedEvent, value); remove => RemoveHandler(DragStartedEvent, value); }
    public event RoutedEventHandler DragFinished { add => AddHandler(DragFinishedEvent, value); remove => RemoveHandler(DragFinishedEvent, value); }
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private Point? _dragStart;
    private DownloadItem? Item => DataContext as DownloadItem;
    private App? BrowserApp => Application.Current as App;

    public DownloadRow()
    {
        InitializeComponent();
        _refresh.Tick += (_, _) => Refresh();
        DataContextChanged += (_, _) => { _dragStart = null; Refresh(); };
    }
    private void Row_Loaded(object sender, RoutedEventArgs e) { Refresh(); _refresh.Start(); }
    private void Row_Unloaded(object sender, RoutedEventArgs e) { _refresh.Stop(); _dragStart = null; }
    private static void ActionButton(Button button, string glyph, string label, bool visible)
    {
        button.Content = glyph; button.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(button, label);
        button.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }
    private void Refresh()
    {
        if (Item is not { } item) return;
        MinHeight = Compact ? 54 : 68;
        RowSurface.Padding = new Thickness(Compact ? 6 : 10);
        FilenameText.FontSize = Compact ? 12 : 13;
        StatusText.Text = DesktopDownloadActions.Status(item);
        StatusText.ToolTip = StatusText.Text;
        DateText.Text = item.StartedUtc.ToLocalTime().ToString("g");
        DateText.Visibility = Compact ? Visibility.Collapsed : Visibility.Visible;
        Progress.Visibility = item.ShowProgressBar ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = item.TotalBytes <= 0 && item.State == DownloadState.InProgress;
        Progress.Value = item.ProgressPercent;
        bool available = DesktopDownloadActions.TryGetCompletedPath(item, out _);
        ActionButton(Primary, available ? "\uE8A7" : item.CanPause ? "\uE769" : "\uE768", available ? "Open file" : item.CanPause ? "Pause download" : "Resume download", available || item.CanPause || item.CanResume);
        ActionButton(Secondary, available ? "\uE8B7" : "\uE711", available ? "Show in folder" : "Cancel download", available || item.CanCancel);
    }
    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        if (Item is not { } item || BrowserApp is not { } app || !DesktopDownloadActions.IsOwned(app, item)) return;
        var owner = Window.GetWindow(this) ?? app.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? app.MainWindow;
        if (item.IsCompleted && owner != null) DesktopDownloadActions.Open(app, owner, item);
        else if (item.CanPause) item.Pause();
        else if (item.CanResume) item.Resume();
        Refresh();
    }
    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        if (Item is not { } item || BrowserApp is not { } app || !DesktopDownloadActions.IsOwned(app, item)) return;
        if (item.IsCompleted) DesktopDownloadActions.Reveal(app, item);
        else if (item.CanCancel) item.Cancel();
        Refresh();
    }
    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (Item is not { } item || BrowserApp is not { } app) return;
        var menu = new ContextMenu();
        void Add(string title, Action action) { var entry = new MenuItem { Header = title }; entry.Click += (_, _) => action(); menu.Items.Add(entry); }
        void Copy(string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            try { Clipboard.SetText(value); }
            catch (System.Runtime.InteropServices.ExternalException) { }
        }
        Add("Copy filename", () => Copy(item.FileName));
        if (Uri.TryCreate(item.Url, UriKind.Absolute, out var source) && source.Scheme is "https" or "http")
            Add("Copy source link", () => Copy(item.Url));
        if (DesktopDownloadActions.CanRemove(item)) Add("Remove from list (keep file)", () => DesktopDownloadActions.Remove(app, item));
        menu.PlacementTarget = More; menu.IsOpen = true;
    }
    private void Row_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = UiShellHelper.FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) == null ? e.GetPosition(this) : null;
    }
    private void Row_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) { _dragStart = null; return; }
        var current = e.GetPosition(this);
        if (Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragStart = null;
        if (Item is not { } item || BrowserApp is not { } app || !DesktopDownloadActions.IsOwned(app, item) || !DesktopDownloadActions.TryGetCompletedPath(item, out var path)) { Refresh(); return; }
        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, new[] { path });
        RaiseEvent(new RoutedEventArgs(DragStartedEvent, this));
        try { DragDrop.DoDragDrop(this, data, DragDropEffects.Copy); }
        catch (System.Runtime.InteropServices.ExternalException) { }
        catch (InvalidOperationException) { }
        finally { RaiseEvent(new RoutedEventArgs(DragFinishedEvent, this)); Refresh(); }
    }
}

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SearchBrowser.Controls;
using SearchBrowser.Helpers;
using SearchBrowser.Models;
using SearchBrowser.Services;

namespace SearchBrowser.Views;

public sealed class TabMemoryRow
{
    public string TabId { get; init; } = string.Empty;
    public string SpaceIcon { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Host { get; init; } = string.Empty;
    public string StatusLabel { get; init; } = string.Empty;
    public string RamLabel { get; init; } = string.Empty;
    public string? RamTooltip { get; init; }
    public string SleepButtonLabel { get; init; } = "Sleep";
    public bool CanToggleSleep { get; init; }
}

public sealed class ProcessMemoryRow
{
    public string Name { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public int Pid { get; init; }
    public long WorkingSetBytes { get; init; }
    public string RamLabel => $"{WorkingSetBytes / (1024.0 * 1024.0):0.0} MB";
}

public partial class TaskManagerWindow : Window
{
    private readonly App _app;
    private readonly Space _activeSpace;
    private readonly Func<IReadOnlyDictionary<string, BrowserPaneHost>> _getPanes;
    private readonly Func<Task<int>> _sleepBackgroundTabsAsync;
    private readonly Action<string> _closeTabById;
    private readonly Action<string> _wakeTabById;
    private readonly DispatcherTimer _timer;
    private bool _refreshing;

    public TaskManagerWindow(
        App app,
        Window owner,
        Space activeSpace,
        Func<IReadOnlyDictionary<string, BrowserPaneHost>> getPanes,
        Func<Task<int>> sleepBackgroundTabsAsync,
        Action<string> closeTabById,
        Action<string> wakeTabById)
    {
        InitializeComponent();
        _app = app;
        Owner = owner;
        _activeSpace = activeSpace;
        _getPanes = getPanes;
        _sleepBackgroundTabsAsync = sleepBackgroundTabsAsync;
        _closeTabById = closeTabById;
        _wakeTabById = wakeTabById;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += async (_, _) => await RefreshSnapshotAsync();

        Loaded += async (_, _) =>
        {
            Win32WindowHelper.ApplyWindowChromeEffects(this, _app.IsDarkTheme);
            AnimationHelper.AnimateEntrance(TaskRootBorder, fromY: 8, fromScale: 0.98, ms: 160);
            await RefreshSnapshotAsync();
            _timer.Start();
        };

        Closed += (_, _) => _timer.Stop();
    }

    private async Task RefreshSnapshotAsync()
    {
        if (_refreshing) return;
        _refreshing = true;

        try
        {
            var processRows = new List<ProcessMemoryRow>();
            var seenPids = new HashSet<int>();
            var frameToPid = new Dictionary<uint, int>();

            // Host WPF process
            try
            {
                using var selfProc = Process.GetCurrentProcess();
                seenPids.Add(selfProc.Id);
                processRows.Add(new ProcessMemoryRow
                {
                    Name = "SearchBrowser.exe (UI Shell)",
                    Kind = "Host App",
                    Pid = selfProc.Id,
                    WorkingSetBytes = selfProc.WorkingSet64
                });
            }
            catch { }

            foreach (var (_, env) in _app.EnvironmentManager.GetInitializedEnvironments())
            {
                try
                {
                    var extInfos = await env.GetProcessExtendedInfosAsync();
                    foreach (var ext in extInfos)
                    {
                        int pid = (int)ext.ProcessInfo.ProcessId;
                        foreach (var frame in ext.AssociatedFrameInfos)
                        {
                            frameToPid[frame.FrameId] = pid;
                        }

                        if (!seenPids.Add(pid))
                            continue;

                        long ws = GetProcessWorkingSet(pid);
                        if (ws > 0)
                        {
                            processRows.Add(new ProcessMemoryRow
                            {
                                Name = $"WebView2 {ext.ProcessInfo.Kind}",
                                Kind = ext.ProcessInfo.Kind.ToString(),
                                Pid = pid,
                                WorkingSetBytes = ws
                            });
                        }
                    }
                }
                catch { }
            }

            var pidWorkingSets = processRows.ToDictionary(p => p.Pid, p => p.WorkingSetBytes);
            var panes = _getPanes();
            var pidTabCounts = new Dictionary<int, int>();
            foreach (var tab in _activeSpace.Tabs)
            {
                if (panes.TryGetValue(tab.Id, out var pane) &&
                    pane.FrameId is uint fid &&
                    frameToPid.TryGetValue(fid, out int rPid))
                {
                    pidTabCounts[rPid] = pidTabCounts.GetValueOrDefault(rPid) + 1;
                }
            }

            var tabRows = new List<TabMemoryRow>();

            int sleepingCount = 0;
            foreach (var tab in _activeSpace.Tabs)
            {
                panes.TryGetValue(tab.Id, out var pane);
                bool visible = pane?.Visibility == Visibility.Visible;
                bool sleeping = tab.IsSleeping || pane?.IsSuspended == true;
                if (sleeping) sleepingCount++;

                string status = tab.IsNewTabPage
                    ? "New Tab"
                    : visible
                        ? "Active"
                        : sleeping
                            ? "Sleeping ☾"
                            : pane?.IsWebViewInitialized == true ? "Background" : "Unloaded";

                string ramLabel = "0 MB";
                string? ramTooltip = null;
                if (pane?.FrameId is uint fid &&
                    frameToPid.TryGetValue(fid, out int rPid) &&
                    pidWorkingSets.TryGetValue(rPid, out long bytes))
                {
                    int shareCount = pidTabCounts.GetValueOrDefault(rPid, 1);
                    ramLabel = shareCount > 1
                        ? $"{bytes / (1024.0 * 1024.0):0.0} MB *"
                        : $"{bytes / (1024.0 * 1024.0):0.0} MB";
                    ramTooltip = shareCount > 1
                        ? $"Renderer PID {rPid} is shared across {shareCount} tabs in this Space (full process working set shown)."
                        : $"Renderer PID {rPid} working set.";
                }
                else if (tab.IsNewTabPage || pane?.IsWebViewInitialized != true)
                {
                    ramLabel = "~0 MB";
                }

                tabRows.Add(new TabMemoryRow
                {
                    TabId = tab.Id,
                    SpaceIcon = _activeSpace.Icon,
                    Title = tab.Title,
                    Host = tab.DisplayHost,
                    StatusLabel = status,
                    RamLabel = ramLabel,
                    RamTooltip = ramTooltip,
                    SleepButtonLabel = sleeping ? "Wake" : "Sleep",
                    CanToggleSleep = !tab.IsNewTabPage && !visible && pane?.IsWebViewInitialized == true
                });
            }

            long totalBytes = processRows.Sum(p => p.WorkingSetBytes);
            SummaryText.Text = $"Total RAM: {totalBytes / (1024.0 * 1024.0):0.0} MB  ·  {tabRows.Count} tab(s) ({sleepingCount} sleeping)  ·  {processRows.Count} process(es)";

            TabsListBox.ItemsSource = tabRows;
            ProcessesListBox.ItemsSource = processRows.OrderByDescending(p => p.WorkingSetBytes).ToList();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private static long GetProcessWorkingSet(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.WorkingSet64;
        }
        catch
        {
            return 0;
        }
    }

    private async void SleepBackground_Click(object sender, RoutedEventArgs e)
    {
        await _sleepBackgroundTabsAsync();
        await RefreshSnapshotAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn)
            AnimationHelper.PopElement(btn, 1.12, 0, 170);
        await RefreshSnapshotAsync();
    }

    private async void ToggleTabSleep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tabId }) return;
        var panes = _getPanes();
        if (panes.TryGetValue(tabId, out var pane))
        {
            if (pane.IsSuspended)
                _wakeTabById(tabId);
            else
                await pane.TrySleepAsync();
            await RefreshSnapshotAsync();
        }
    }

    private async void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tabId })
        {
            _closeTabById(tabId);
            await RefreshSnapshotAsync();
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

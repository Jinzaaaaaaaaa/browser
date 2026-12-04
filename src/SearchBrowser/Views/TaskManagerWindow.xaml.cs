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
    public long PrivateBytes { get; init; }
    public long PrivateWorkingSetBytes { get; init; }
    public long WorkingSetBytes { get; init; }
    public int HandleCount { get; init; }
    public int ThreadCount { get; init; }
    public string RamLabel => $"{PrivateWorkingSetBytes / (1024.0 * 1024.0):0.0} MB";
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
                if (ProcessMetricsHelper.SampleProcess(selfProc.Id) is { } selfMetrics)
                {
                    processRows.Add(new ProcessMemoryRow
                    {
                        Name = "Xer.exe (UI Shell)",
                        Kind = "Host App",
                        Pid = selfProc.Id,
                        PrivateBytes = selfMetrics.PrivateBytes,
                        PrivateWorkingSetBytes = selfMetrics.PrivateWorkingSetBytes,
                        WorkingSetBytes = selfMetrics.WorkingSetBytes,
                        HandleCount = selfMetrics.HandleCount,
                        ThreadCount = selfMetrics.ThreadCount
                    });
                }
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

                        if (ProcessMetricsHelper.SampleProcess(pid) is { } procMetrics &&
                            procMetrics.WorkingSetBytes > 0)
                        {
                            processRows.Add(new ProcessMemoryRow
                            {
                                Name = $"WebView2 {ext.ProcessInfo.Kind}",
                                Kind = ext.ProcessInfo.Kind.ToString(),
                                Pid = pid,
                                PrivateBytes = procMetrics.PrivateBytes,
                                PrivateWorkingSetBytes = procMetrics.PrivateWorkingSetBytes,
                                WorkingSetBytes = procMetrics.WorkingSetBytes,
                                HandleCount = procMetrics.HandleCount,
                                ThreadCount = procMetrics.ThreadCount
                            });
                        }
                    }
                }
                catch { }
            }

            var pidPrivateWorkingSets = processRows.ToDictionary(p => p.Pid, p => p.PrivateWorkingSetBytes);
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
                    pidPrivateWorkingSets.TryGetValue(rPid, out long bytes))
                {
                    int shareCount = pidTabCounts.GetValueOrDefault(rPid, 1);
                    ramLabel = shareCount > 1
                        ? $"{bytes / (1024.0 * 1024.0):0.0} MB *"
                        : $"{bytes / (1024.0 * 1024.0):0.0} MB";
                    ramTooltip = shareCount > 1
                        ? $"Renderer PID {rPid} is shared across {shareCount} tabs in this Space (private working set shown)."
                        : $"Renderer PID {rPid} private working set.";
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
                    CanToggleSleep = !tab.IsNewTabPage && !visible && (pane?.IsWebViewInitialized == true || sleeping)
                });
            }

            long totalPrivWsBytes = processRows.Sum(p => p.PrivateWorkingSetBytes);
            long totalPrivBytes = processRows.Sum(p => p.PrivateBytes);
            int totalHandles = processRows.Sum(p => p.HandleCount);
            SummaryText.Text = $"Private WS: {totalPrivWsBytes / (1024.0 * 1024.0):0.0} MB  ·  Commit: {totalPrivBytes / (1024.0 * 1024.0):0.0} MB  ·  {tabRows.Count} tab(s) ({sleepingCount} sleeping)  ·  {processRows.Count} proc(s) · {totalHandles} handles";

            TabsListBox.ItemsSource = tabRows;
            ProcessesListBox.ItemsSource = processRows.OrderByDescending(p => p.PrivateWorkingSetBytes).ToList();
        }
        finally
        {
            _refreshing = false;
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

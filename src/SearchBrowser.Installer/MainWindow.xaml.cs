using System.IO;
using System.Windows;
using System.Windows.Input;
using SearchBrowser.Installer.Services;

namespace SearchBrowser.Installer;

public partial class MainWindow : Window
{
    private enum SetupState
    {
        Ready,
        ConfirmUninstall,
        Busy,
        Completed,
        Failed
    }

    private readonly InstallerLaunchOptions _options;
    private SetupState _state = SetupState.Ready;
    private CancellationTokenSource? _cts;
    private bool _finishedUninstall;

    public MainWindow(InstallerLaunchOptions options)
    {
        _options = options;
        InitializeComponent();
        ConfigureInitialView();
        Loaded += MainWindow_Loaded;
    }

    private void ConfigureInitialView()
    {
        InstallPathText.Text = InstallerEngine.InstallRootDirectory;

        var localZip = InstallerEngine.FindAdjacentLocalPackageZip();
        var repo = InstallerEngine.GetConfiguredRepository(_options.RepoOverride);

        if (!string.IsNullOrWhiteSpace(_options.PackageUrlOverride))
        {
            SourceText.Text = _options.PackageUrlOverride;
        }
        else if (localZip != null && InstallerEngine.IsPlaceholderRepository(repo) && string.IsNullOrWhiteSpace(_options.RepoOverride))
        {
            SourceText.Text = $"Local archive ({Path.GetFileName(localZip)})";
        }
        else if (InstallerEngine.IsPlaceholderRepository(repo))
        {
            SourceText.Text = $"GitHub placeholder ({repo}) — set -GitHubRepo or --repo";
        }
        else
        {
            SourceText.Text = $"GitHub Releases · {repo}";
        }

        if (_options.Uninstall)
        {
            EnterUninstallConfirmationMode();
            return;
        }

        bool isInstalled = InstallerEngine.IsInstalled();
        if (isInstalled)
        {
            var version = InstallerEngine.GetInstalledVersion();
            TitleText.Text = "Update Search Browser";
            SubtitleText.Text = string.IsNullOrWhiteSpace(version)
                ? "Downloads the newest release and updates your existing installation while keeping bookmarks and settings."
                : $"Installed version {version}. Downloads the newest release while keeping bookmarks and settings.";
            PrimaryBtn.Content = "Download & Update";
            UninstallBtn.Visibility = Visibility.Visible;
        }
        else
        {
            TitleText.Text = "Install Search Browser";
            SubtitleText.Text = "Automatically downloads the latest Search Browser release and installs it for your Windows account.";
            PrimaryBtn.Content = "Download & Install";
            UninstallBtn.Visibility = Visibility.Collapsed;
        }

        _state = SetupState.Ready;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_options.AutoUpdate && !_options.Uninstall && _state == SetupState.Ready)
        {
            await RunInstallOrUpdateAsync();
        }
    }

    private void EnterUninstallConfirmationMode()
    {
        _state = SetupState.ConfirmUninstall;
        TitleText.Text = "Uninstall Search Browser";
        SubtitleText.Text = "Removes Search Browser and its shortcuts from your Windows account.";
        InstallOptionsPanel.Visibility = Visibility.Collapsed;
        UninstallOptionsPanel.Visibility = Visibility.Visible;
        ProgressPanel.Visibility = Visibility.Collapsed;
        StatusMessageText.Visibility = Visibility.Collapsed;
        UninstallBtn.Visibility = Visibility.Collapsed;
        SecondaryBtn.Content = "Cancel";
        PrimaryBtn.Content = "Uninstall";
        PrimaryBtn.Visibility = Visibility.Visible;
        PrimaryBtn.IsEnabled = true;
    }

    private async void Primary_Click(object sender, RoutedEventArgs e)
    {
        switch (_state)
        {
            case SetupState.Ready:
            case SetupState.Failed:
                if (_options.Uninstall)
                    await RunUninstallAsync();
                else
                    await RunInstallOrUpdateAsync();
                break;

            case SetupState.ConfirmUninstall:
                await RunUninstallAsync();
                break;

            case SetupState.Completed:
                if (!_finishedUninstall && LaunchAfterInstallCheck.IsChecked == true)
                    InstallerEngine.LaunchInstalledBrowser();
                Close();
                break;
        }
    }

    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        if (_state == SetupState.Busy)
        {
            _cts?.Cancel();
            SecondaryBtn.IsEnabled = false;
            ProgressStageText.Text = "Cancelling...";
            return;
        }

        if (_state == SetupState.ConfirmUninstall && !_options.Uninstall)
        {
            UninstallOptionsPanel.Visibility = Visibility.Collapsed;
            InstallOptionsPanel.Visibility = Visibility.Visible;
            SecondaryBtn.Content = "Close";
            ConfigureInitialView();
            return;
        }

        Close();
    }

    private void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        EnterUninstallConfirmationMode();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_state == SetupState.Busy)
            _cts?.Cancel();
        Close();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _state != SetupState.Busy)
        {
            e.Handled = true;
            Close();
        }
    }

    private async Task RunInstallOrUpdateAsync()
    {
        EnterBusyMode();
        _finishedUninstall = false;
        _cts = new CancellationTokenSource();

        var desktop = DesktopShortcutCheck.IsChecked == true;
        var startMenu = StartMenuShortcutCheck.IsChecked == true;
        var progress = new Progress<InstallProgressReport>(UpdateProgress);

        try
        {
            await InstallerEngine.InstallOrUpdateAsync(
                _options,
                desktop,
                startMenu,
                ConfirmCloseRunningBrowser,
                progress,
                _cts.Token);

            _state = SetupState.Completed;
            ProgressPanel.Visibility = Visibility.Collapsed;
            StatusMessageText.Text = "Search Browser is installed and ready.";
            StatusMessageText.Visibility = Visibility.Visible;
            SecondaryBtn.Content = "Close";
            SecondaryBtn.IsEnabled = true;
            PrimaryBtn.Content = LaunchAfterInstallCheck.IsChecked == true ? "Launch Browser" : "Done";
            PrimaryBtn.Visibility = Visibility.Visible;
            PrimaryBtn.IsEnabled = true;

            if (_options.AutoUpdate)
            {
                if (LaunchAfterInstallCheck.IsChecked == true)
                    InstallerEngine.LaunchInstalledBrowser();
                Close();
            }
        }
        catch (OperationCanceledException)
        {
            EnterFailureMode("Installation cancelled.");
        }
        catch (Exception ex)
        {
            EnterFailureMode(ex.Message);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
        }
    }

    private async Task RunUninstallAsync()
    {
        EnterBusyMode();
        _finishedUninstall = true;
        _cts = new CancellationTokenSource();

        bool removeData = RemoveDataCheck.IsChecked == true;
        var progress = new Progress<InstallProgressReport>(UpdateProgress);

        try
        {
            await InstallerEngine.UninstallAsync(
                removeData,
                ConfirmCloseRunningBrowser,
                progress,
                _cts.Token);

            _state = SetupState.Completed;
            ProgressPanel.Visibility = Visibility.Collapsed;
            StatusMessageText.Text = removeData
                ? "Search Browser and local browsing data have been removed."
                : "Search Browser has been removed. Your local Data folder was preserved.";
            StatusMessageText.Visibility = Visibility.Visible;
            SecondaryBtn.Visibility = Visibility.Collapsed;
            PrimaryBtn.Content = "Done";
            PrimaryBtn.Visibility = Visibility.Visible;
            PrimaryBtn.IsEnabled = true;
        }
        catch (OperationCanceledException)
        {
            EnterFailureMode("Uninstall cancelled.");
        }
        catch (Exception ex)
        {
            EnterFailureMode(ex.Message);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
        }
    }

    private void EnterBusyMode()
    {
        _state = SetupState.Busy;
        InstallOptionsPanel.Visibility = Visibility.Collapsed;
        UninstallOptionsPanel.Visibility = Visibility.Collapsed;
        UninstallBtn.Visibility = Visibility.Collapsed;
        StatusMessageText.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        InstallProgressBar.IsIndeterminate = true;
        InstallProgressBar.Value = 0;
        ProgressStageText.Text = "Starting...";
        ProgressDetailText.Text = string.Empty;
        SecondaryBtn.Content = "Cancel";
        SecondaryBtn.IsEnabled = true;
        SecondaryBtn.Visibility = Visibility.Visible;
        PrimaryBtn.IsEnabled = false;
        PrimaryBtn.Visibility = Visibility.Collapsed;
    }

    private void EnterFailureMode(string message)
    {
        _state = SetupState.Failed;
        ProgressPanel.Visibility = Visibility.Collapsed;
        StatusMessageText.Text = message;
        StatusMessageText.Visibility = Visibility.Visible;
        SecondaryBtn.Content = "Close";
        SecondaryBtn.IsEnabled = true;
        SecondaryBtn.Visibility = Visibility.Visible;
        PrimaryBtn.Content = "Try Again";
        PrimaryBtn.Visibility = Visibility.Visible;
        PrimaryBtn.IsEnabled = true;
    }

    private void UpdateProgress(InstallProgressReport report)
    {
        ProgressStageText.Text = report.Stage;
        ProgressDetailText.Text = report.Detail;

        if (report.Percent.HasValue)
        {
            InstallProgressBar.IsIndeterminate = false;
            InstallProgressBar.Value = report.Percent.Value;
        }
        else
        {
            InstallProgressBar.IsIndeterminate = true;
        }
    }

    private bool ConfirmCloseRunningBrowser()
    {
        if (Dispatcher.CheckAccess())
            return true;

        return Dispatcher.Invoke(() => true);
    }
}

namespace SearchBrowser.Views;

public partial class MainWindow
{
    private HistoryWindow? _historyWindow;
    private DownloadsWindow? _downloadsWindow;

    private void OpenManagementView(string section)
    {
        if (section == "History")
        {
            if (_historyWindow != null) { _historyWindow.Activate(); return; }
            _historyWindow = new HistoryWindow(_app, this);
            _historyWindow.OpenUrlRequested += (_, url) => OpenNewTab(url, switchToTab: true);
            _historyWindow.Closed += (_, _) => _historyWindow = null;
            _historyWindow.Show();
        }
        else
        {
            if (_downloadsWindow != null) { _downloadsWindow.Activate(); return; }
            _downloadsWindow = new DownloadsWindow(_app) { Owner = this };
            _downloadsWindow.Closed += (_, _) => _downloadsWindow = null;
            _downloadsWindow.Show();
        }
    }
}

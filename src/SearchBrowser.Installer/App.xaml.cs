using System.Windows;

namespace SearchBrowser.Installer;

public sealed record InstallerLaunchOptions(
    bool AutoUpdate,
    bool Uninstall,
    string? RepoOverride,
    string? PackageUrlOverride);

public partial class App : Application
{
    public static InstallerLaunchOptions LaunchOptions { get; private set; } =
        new(false, false, null, null);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        LaunchOptions = ParseArgs(e.Args);

        var window = new MainWindow(LaunchOptions);
        MainWindow = window;
        window.Show();
    }

    internal static InstallerLaunchOptions ParseArgs(string[] args)
    {
        bool autoUpdate = false;
        bool uninstall = false;
        string? repo = null;
        string? packageUrl = null;

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "--update", StringComparison.OrdinalIgnoreCase))
            {
                autoUpdate = true;
            }
            else if (string.Equals(arg, "--uninstall", StringComparison.OrdinalIgnoreCase))
            {
                uninstall = true;
            }
            else if (string.Equals(arg, "--repo", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                repo = args[++i].Trim();
            }
            else if (string.Equals(arg, "--package-url", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                packageUrl = args[++i].Trim();
            }
        }

        return new InstallerLaunchOptions(autoUpdate, uninstall, repo, packageUrl);
    }
}

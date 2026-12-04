using System.Windows;

namespace SearchBrowser.Installer;

public sealed record InstallerLaunchOptions(
    bool AutoUpdate,
    bool Uninstall,
    string? RepoOverride,
    string? PackageUrlOverride,
    string? UpdateDirectory = null,
    string? DataDirectory = null);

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
        string? updateDirectory = null;
        string? dataDirectory = null;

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
            else if (arg == "--update-directory" && i + 1 < args.Length) updateDirectory = args[++i];
            else if (arg == "--data-directory" && i + 1 < args.Length) dataDirectory = args[++i];
        }

        if (updateDirectory != null && (!autoUpdate || uninstall || !System.IO.Path.IsPathFullyQualified(updateDirectory) ||
            !System.IO.File.Exists(System.IO.Path.Combine(updateDirectory, "Xer.exe")) || dataDirectory == null ||
            !System.IO.Path.IsPathFullyQualified(dataDirectory) || !System.IO.Directory.Exists(dataDirectory)))
            throw new ArgumentException("In-place updates require an existing Xer application and data directory.");
        return new InstallerLaunchOptions(autoUpdate, uninstall, repo, packageUrl, updateDirectory, dataDirectory);
    }
}

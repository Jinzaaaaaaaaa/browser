namespace Xer.Mobile.Services;

/// <summary>
/// Manages Dark/Light desktop-parity theme switching and Android system bar styling.
/// </summary>
public static class XerThemeManager
{
    private static bool _followSystem;
    private static bool _themeObserverAttached;
    public static bool IsDarkTheme { get; private set; } = true;

    public static event Action? ThemeChanged;

    public static void ApplyTheme(string? themeName)
    {
        var app = Application.Current;
        if (app == null)
            return;
        _followSystem = string.Equals(themeName, "System", StringComparison.OrdinalIgnoreCase);
        bool isDark = _followSystem ? app.PlatformAppTheme != AppTheme.Light : !string.Equals(themeName, "Light", StringComparison.OrdinalIgnoreCase);
        IsDarkTheme = isDark;
        if (!_themeObserverAttached)
        {
            app.RequestedThemeChanged += (_, _) => { if (_followSystem) ApplyTheme("System"); };
            _themeObserverAttached = true;
        }
        app.UserAppTheme = _followSystem ? AppTheme.Unspecified : isDark ? AppTheme.Dark : AppTheme.Light;

        var merged = app.Resources.MergedDictionaries;
        ResourceDictionary nextDict = isDark
            ? new Themes.DarkTheme()
            : new Themes.LightTheme();

        if (merged.Count > 0)
        {
            merged.Clear();
        }
        merged.Add(nextDict);

        foreach (var kvp in nextDict)
        {
            app.Resources[kvp.Key] = kvp.Value;
        }

        if (app.Windows.Count > 0 && app.Windows[0].Page is NavigationPage navPage)
        {
            navPage.BarBackgroundColor = GetColor("BgSidebarColor", isDark ? "#0A0A0A" : "#F5F5F5");
            navPage.BarTextColor = GetColor("TextPrimaryColor", isDark ? "#FAFAFA" : "#0A0A0A");
        }

        ApplySystemBars(isDark);
        ThemeChanged?.Invoke();
    }

    public static Color GetColor(string key, string fallbackHex = "#000000")
    {
        if (Application.Current?.Resources.TryGetValue(key, out var val) == true && val is Color c)
            return c;
        return Color.FromArgb(fallbackHex);
    }

    public static void ApplySystemBars(bool isDark)
    {
#if ANDROID
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var activity = Platform.CurrentActivity;
            var window = activity?.Window;
            if (window == null)
                return;

            var statusBarColor = global::Android.Graphics.Color.ParseColor(isDark ? "#0A0A0A" : "#F5F5F5");
            var navBarColor = global::Android.Graphics.Color.ParseColor(isDark ? "#0A0A0A" : "#F5F5F5");

            if (OperatingSystem.IsAndroidVersionAtLeast(21) && !OperatingSystem.IsAndroidVersionAtLeast(35))
            {
                window.AddFlags(global::Android.Views.WindowManagerFlags.DrawsSystemBarBackgrounds);
                window.ClearFlags(global::Android.Views.WindowManagerFlags.TranslucentStatus);
                window.SetStatusBarColor(statusBarColor);
                window.SetNavigationBarColor(navBarColor);
            }

            var decorView = window.DecorView;
            if (decorView != null)
            {
                var controller = AndroidX.Core.View.WindowCompat.GetInsetsController(window, decorView);
                if (controller != null)
                {
                    controller.AppearanceLightStatusBars = !isDark;
                    controller.AppearanceLightNavigationBars = !isDark;
                }
            }
        });
#endif
    }
}

using System.Windows;

namespace SearchBrowser.Helpers;

public static class MotionSettings
{
    public static readonly DependencyProperty AnimationsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "AnimationsEnabled",
            typeof(bool),
            typeof(MotionSettings),
            new PropertyMetadata(true));

    public static bool GlobalAnimationsEnabled { get; private set; } = true;

    public static bool GetAnimationsEnabled(DependencyObject element) =>
        (bool)element.GetValue(AnimationsEnabledProperty);

    public static void SetAnimationsEnabled(DependencyObject element, bool value) =>
        element.SetValue(AnimationsEnabledProperty, value);

    public static bool IsMotionEnabled() => true;

    public static void Sync(bool enableInSettings)
    {
        GlobalAnimationsEnabled = true;
        if (Application.Current != null)
        {
            Application.Current.Resources["AppAnimationsEnabled"] = true;
        }
    }
}

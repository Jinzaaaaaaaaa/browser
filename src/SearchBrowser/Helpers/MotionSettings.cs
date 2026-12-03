using System.Windows;
using System.Windows.Media;

namespace SearchBrowser.Helpers;

public static class MotionSettings
{
    public static readonly DependencyProperty AnimationsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "AnimationsEnabled",
            typeof(bool),
            typeof(MotionSettings),
            new PropertyMetadata(true));

    public static readonly DependencyProperty UseButtonInteractionTransformProperty =
        DependencyProperty.RegisterAttached(
            "UseButtonInteractionTransform",
            typeof(bool),
            typeof(MotionSettings),
            new PropertyMetadata(false, OnUseButtonInteractionTransformChanged));

    public static bool GlobalAnimationsEnabled { get; private set; } = true;

    public static bool GetAnimationsEnabled(DependencyObject element) =>
        (bool)element.GetValue(AnimationsEnabledProperty);

    public static void SetAnimationsEnabled(DependencyObject element, bool value) =>
        element.SetValue(AnimationsEnabledProperty, value);

    public static bool GetUseButtonInteractionTransform(DependencyObject element) =>
        (bool)element.GetValue(UseButtonInteractionTransformProperty);

    public static void SetUseButtonInteractionTransform(DependencyObject element, bool value) =>
        element.SetValue(UseButtonInteractionTransformProperty, value);

    private static void OnUseButtonInteractionTransformChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element || e.NewValue is not true)
            return;

        if (element.RenderTransform is TransformGroup existing &&
            !existing.IsFrozen &&
            existing.Children.Count >= 4 &&
            existing.Children[0] is ScaleTransform s0 && !s0.IsFrozen &&
            existing.Children[1] is ScaleTransform s1 && !s1.IsFrozen &&
            existing.Children[2] is TranslateTransform t2 && !t2.IsFrozen &&
            existing.Children[3] is RotateTransform r3 && !r3.IsFrozen)
        {
            return;
        }

        var group = new TransformGroup();
        group.Children.Add(new ScaleTransform(1, 1));
        group.Children.Add(new ScaleTransform(1, 1));
        group.Children.Add(new TranslateTransform(0, 0));
        group.Children.Add(new RotateTransform(0));
        element.RenderTransform = group;
    }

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

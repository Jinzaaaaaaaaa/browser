using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SearchBrowser.Helpers;

/// <summary>
/// Animates GridLength properties (such as ColumnDefinition.Width) smoothly using WPF's animation pipeline.
/// </summary>
public sealed class GridLengthAnimation : AnimationTimeline
{
    public static readonly DependencyProperty FromProperty = DependencyProperty.Register(
        nameof(From), typeof(GridLength), typeof(GridLengthAnimation));

    public static readonly DependencyProperty ToProperty = DependencyProperty.Register(
        nameof(To), typeof(GridLength), typeof(GridLengthAnimation));

    public static readonly DependencyProperty EasingFunctionProperty = DependencyProperty.Register(
        nameof(EasingFunction), typeof(IEasingFunction), typeof(GridLengthAnimation));

    public GridLength From
    {
        get => (GridLength)GetValue(FromProperty);
        set => SetValue(FromProperty, value);
    }

    public GridLength To
    {
        get => (GridLength)GetValue(ToProperty);
        set => SetValue(ToProperty, value);
    }

    public IEasingFunction? EasingFunction
    {
        get => (IEasingFunction?)GetValue(EasingFunctionProperty);
        set => SetValue(EasingFunctionProperty, value);
    }

    public override Type TargetPropertyType => typeof(GridLength);

    protected override Freezable CreateInstanceCore() => new GridLengthAnimation();

    public override object GetCurrentValue(object defaultOriginValue, object defaultDestinationValue, AnimationClock animationClock)
    {
        var fromVal = From.GridUnitType == GridUnitType.Pixel ? From.Value : ((GridLength)defaultOriginValue).Value;
        var toVal = To.GridUnitType == GridUnitType.Pixel ? To.Value : ((GridLength)defaultDestinationValue).Value;

        var progress = animationClock.CurrentProgress ?? 0.0;
        if (EasingFunction != null)
            progress = EasingFunction.Ease(progress);

        var currentVal = fromVal + (toVal - fromVal) * progress;
        return new GridLength(Math.Max(0, currentVal), GridUnitType.Pixel);
    }
}

/// <summary>
/// Reusable hardware-accelerated WPF animation helpers with smooth cubic easing curves and reduced-motion support.
/// </summary>
public static class AnimationHelper
{
    private static readonly IEasingFunction DefaultEaseOut = new CubicEase { EasingMode = EasingMode.EaseOut };
    private static readonly IEasingFunction DefaultEaseIn = new CubicEase { EasingMode = EasingMode.EaseIn };

    public static void EnsureTransformGroup(
        UIElement element,
        out ScaleTransform scale,
        out TranslateTransform translate,
        out RotateTransform rotate)
    {
        if (element.RenderTransform is TransformGroup tg4 &&
            !tg4.IsFrozen &&
            tg4.Children.Count >= 4 &&
            tg4.Children[0] is ScaleTransform s0 && !s0.IsFrozen &&
            tg4.Children[1] is ScaleTransform actionScale && !actionScale.IsFrozen &&
            tg4.Children[2] is TranslateTransform actionTranslate && !actionTranslate.IsFrozen &&
            tg4.Children[3] is RotateTransform actionRotate && !actionRotate.IsFrozen)
        {
            scale = actionScale;
            translate = actionTranslate;
            rotate = actionRotate;
            return;
        }

        if (element.RenderTransform is TransformGroup tg3 &&
            !tg3.IsFrozen &&
            tg3.Children.Count >= 3 &&
            tg3.Children[0] is ScaleTransform s3 && !s3.IsFrozen &&
            tg3.Children[1] is TranslateTransform t3 && !t3.IsFrozen &&
            tg3.Children[2] is RotateTransform r3 && !r3.IsFrozen)
        {
            scale = s3;
            translate = t3;
            rotate = r3;
            return;
        }

        scale = new ScaleTransform(1, 1);
        translate = new TranslateTransform(0, 0);
        rotate = new RotateTransform(0);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(translate);
        group.Children.Add(rotate);
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = group;
    }

    public static TranslateTransform EnsureMutableTranslateTransform(UIElement element)
    {
        if (element.RenderTransform is TransformGroup tg &&
            !tg.IsFrozen &&
            tg.Children.OfType<TranslateTransform>().FirstOrDefault() is { IsFrozen: false } existing)
        {
            return existing;
        }

        EnsureTransformGroup(element, out _, out var translate, out _);
        return translate;
    }

    public static void FadeInSlideDown(UIElement element, TranslateTransform? translate, double fromY = -14, double toY = 0, double ms = 180, Action? onCompleted = null)
    {
        if (!MotionSettings.IsMotionEnabled())
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
            if (translate != null)
            {
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = toY;
            }
            onCompleted?.Invoke();
            return;
        }

        element.Opacity = 0;
        var daO = new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            EasingFunction = DefaultEaseOut
        };
        if (translate != null)
        {
            translate.Y = fromY;
            var daY = new DoubleAnimation(fromY, toY, new Duration(TimeSpan.FromMilliseconds(ms)))
            {
                EasingFunction = DefaultEaseOut
            };
            translate.BeginAnimation(TranslateTransform.YProperty, daY);
        }
        if (onCompleted != null)
            daO.Completed += (_, _) => onCompleted();

        element.BeginAnimation(UIElement.OpacityProperty, daO);
    }

    public static void FadeOutSlideUp(UIElement element, TranslateTransform? translate, double fromY = 0, double toY = -14, double ms = 140, Action? onCompleted = null)
    {
        if (!MotionSettings.IsMotionEnabled())
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 0;
            if (translate != null)
            {
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = toY;
            }
            onCompleted?.Invoke();
            return;
        }

        var daO = new DoubleAnimation(element.Opacity, 0, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            EasingFunction = DefaultEaseIn
        };
        if (translate != null)
        {
            var daY = new DoubleAnimation(translate.Y, toY, new Duration(TimeSpan.FromMilliseconds(ms)))
            {
                EasingFunction = DefaultEaseIn
            };
            translate.BeginAnimation(TranslateTransform.YProperty, daY);
        }
        if (onCompleted != null)
            daO.Completed += (_, _) => onCompleted();

        element.BeginAnimation(UIElement.OpacityProperty, daO);
    }

    public static void FadeInSlideUp(UIElement element, TranslateTransform? translate, double fromY = 20, double toY = 0, double ms = 220, Action? onCompleted = null)
    {
        if (!MotionSettings.IsMotionEnabled())
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
            if (translate != null)
            {
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = toY;
            }
            onCompleted?.Invoke();
            return;
        }

        element.Opacity = 0;
        var daO = new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            EasingFunction = DefaultEaseOut
        };
        if (translate != null)
        {
            translate.Y = fromY;
            var daY = new DoubleAnimation(fromY, toY, new Duration(TimeSpan.FromMilliseconds(ms)))
            {
                EasingFunction = DefaultEaseOut
            };
            translate.BeginAnimation(TranslateTransform.YProperty, daY);
        }
        if (onCompleted != null)
            daO.Completed += (_, _) => onCompleted();

        element.BeginAnimation(UIElement.OpacityProperty, daO);
    }

    public static void FadeOutSlideDown(UIElement element, TranslateTransform? translate, double fromY = 0, double toY = 20, double ms = 150, Action? onCompleted = null)
    {
        if (!MotionSettings.IsMotionEnabled())
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 0;
            if (translate != null)
            {
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = toY;
            }
            onCompleted?.Invoke();
            return;
        }

        var daO = new DoubleAnimation(element.Opacity, 0, new Duration(TimeSpan.FromMilliseconds(ms)))
        {
            EasingFunction = DefaultEaseIn
        };
        if (translate != null)
        {
            var daY = new DoubleAnimation(translate.Y, toY, new Duration(TimeSpan.FromMilliseconds(ms)))
            {
                EasingFunction = DefaultEaseIn
            };
            translate.BeginAnimation(TranslateTransform.YProperty, daY);
        }
        if (onCompleted != null)
            daO.Completed += (_, _) => onCompleted();

        element.BeginAnimation(UIElement.OpacityProperty, daO);
    }

    public static void AnimateEntrance(UIElement element, double fromY = 8, double fromScale = 0.96, double ms = 160)
    {
        EnsureTransformGroup(element, out var scale, out var translate, out _);

        if (!MotionSettings.IsMotionEnabled())
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
            translate.Y = 0;
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            return;
        }

        element.Opacity = 0;
        var dur = TimeSpan.FromMilliseconds(ms);
        var fade = new DoubleAnimation(0, 1, dur) { EasingFunction = DefaultEaseOut, FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) => element.Opacity = 1;
        element.BeginAnimation(UIElement.OpacityProperty, fade);

        if (Math.Abs(fromY) > 0.1)
        {
            translate.Y = 0;
            var slide = new DoubleAnimation(fromY, 0, dur) { EasingFunction = DefaultEaseOut, FillBehavior = FillBehavior.Stop };
            translate.BeginAnimation(TranslateTransform.YProperty, slide);
        }

        if (Math.Abs(fromScale - 1.0) > 0.005)
        {
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            var sx = new DoubleAnimation(fromScale, 1.0, dur) { EasingFunction = DefaultEaseOut, FillBehavior = FillBehavior.Stop };
            var sy = new DoubleAnimation(fromScale, 1.0, dur) { EasingFunction = DefaultEaseOut, FillBehavior = FillBehavior.Stop };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, sy);
        }
    }

    public static void SpinElement(UIElement element, double degrees = 360, double ms = 320)
    {
        if (!MotionSettings.IsMotionEnabled())
            return;

        EnsureTransformGroup(element, out _, out _, out var rotate);
        rotate.Angle = 0;
        var anim = new DoubleAnimation(0, degrees, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = DefaultEaseOut,
            FillBehavior = FillBehavior.Stop
        };
        rotate.BeginAnimation(RotateTransform.AngleProperty, anim);
    }

    public static void SpinLoop(UIElement element, double periodMs = 800, double stopAfterMs = 700)
    {
        if (!MotionSettings.IsMotionEnabled())
            return;

        EnsureTransformGroup(element, out _, out _, out var rotate);
        rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(periodMs))
        {
            RepeatBehavior = RepeatBehavior.Forever
        });
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(stopAfterMs) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            rotate.Angle = 0;
        };
        timer.Start();
    }

    public static void NudgeElement(UIElement element, double dx, double dy = 0, double ms = 165)
    {
        if (!MotionSettings.IsMotionEnabled())
            return;

        EnsureTransformGroup(element, out _, out var translate, out _);
        var dur = TimeSpan.FromMilliseconds(ms);
        var mid = KeyTime.FromPercent(0.38);
        var end = KeyTime.FromPercent(1.0);

        if (Math.Abs(dx) > 0.1)
        {
            translate.X = 0;
            var kx = new DoubleAnimationUsingKeyFrames { Duration = dur, FillBehavior = FillBehavior.Stop };
            kx.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            kx.KeyFrames.Add(new SplineDoubleKeyFrame(dx, mid, new KeySpline(0.2, 0.9, 0.3, 1.0)));
            kx.KeyFrames.Add(new SplineDoubleKeyFrame(0, end, new KeySpline(0.25, 0.8, 0.25, 1.0)));
            translate.BeginAnimation(TranslateTransform.XProperty, kx);
        }

        if (Math.Abs(dy) > 0.1)
        {
            translate.Y = 0;
            var ky = new DoubleAnimationUsingKeyFrames { Duration = dur, FillBehavior = FillBehavior.Stop };
            ky.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            ky.KeyFrames.Add(new SplineDoubleKeyFrame(dy, mid, new KeySpline(0.2, 0.9, 0.3, 1.0)));
            ky.KeyFrames.Add(new SplineDoubleKeyFrame(0, end, new KeySpline(0.25, 0.8, 0.25, 1.0)));
            translate.BeginAnimation(TranslateTransform.YProperty, ky);
        }
    }

    public static void PopElement(UIElement element, double peakScale = 1.24, double tiltDeg = 0, double ms = 220)
    {
        if (!MotionSettings.IsMotionEnabled())
            return;

        EnsureTransformGroup(element, out var scale, out _, out var rotate);
        var dur = TimeSpan.FromMilliseconds(ms);
        var start = KeyTime.FromPercent(0);
        var mid = KeyTime.FromPercent(0.45);
        var end = KeyTime.FromPercent(1.0);

        scale.ScaleX = 1;
        scale.ScaleY = 1;
        var kx = new DoubleAnimationUsingKeyFrames { Duration = dur, FillBehavior = FillBehavior.Stop };
        kx.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.78, start));
        kx.KeyFrames.Add(new SplineDoubleKeyFrame(peakScale, mid, new KeySpline(0.2, 0.9, 0.3, 1.0)));
        kx.KeyFrames.Add(new SplineDoubleKeyFrame(1.0, end, new KeySpline(0.25, 0.85, 0.35, 1.0)));

        var ky = new DoubleAnimationUsingKeyFrames { Duration = dur, FillBehavior = FillBehavior.Stop };
        ky.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.78, start));
        ky.KeyFrames.Add(new SplineDoubleKeyFrame(peakScale, mid, new KeySpline(0.2, 0.9, 0.3, 1.0)));
        ky.KeyFrames.Add(new SplineDoubleKeyFrame(1.0, end, new KeySpline(0.25, 0.85, 0.35, 1.0)));

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, kx);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, ky);

        if (Math.Abs(tiltDeg) > 0.1)
        {
            rotate.Angle = 0;
            var rot = new DoubleAnimation(tiltDeg, 0, dur)
            {
                EasingFunction = DefaultEaseOut,
                FillBehavior = FillBehavior.Stop
            };
            rotate.BeginAnimation(RotateTransform.AngleProperty, rot);
        }
    }

    public static void ShakeHorizontal(UIElement element, double amplitude = 6.5, double ms = 230)
    {
        if (!MotionSettings.IsMotionEnabled())
            return;

        EnsureTransformGroup(element, out _, out var translate, out _);
        translate.X = 0;
        var kx = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(ms),
            FillBehavior = FillBehavior.Stop
        };
        kx.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromPercent(0.0)));
        kx.KeyFrames.Add(new LinearDoubleKeyFrame(-amplitude, KeyTime.FromPercent(0.20)));
        kx.KeyFrames.Add(new LinearDoubleKeyFrame(amplitude, KeyTime.FromPercent(0.42)));
        kx.KeyFrames.Add(new LinearDoubleKeyFrame(-amplitude * 0.6, KeyTime.FromPercent(0.64)));
        kx.KeyFrames.Add(new LinearDoubleKeyFrame(amplitude * 0.35, KeyTime.FromPercent(0.84)));
        kx.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1.0)));
        translate.BeginAnimation(TranslateTransform.XProperty, kx);
    }

    public static void SetDropTargetHighlight(UIElement element, bool highlighted)
    {
        EnsureTransformGroup(element, out var scale, out _, out _);
        double target = highlighted ? 1.06 : 1.0;

        if (!MotionSettings.IsMotionEnabled())
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = target;
            scale.ScaleY = target;
            return;
        }

        var dur = TimeSpan.FromMilliseconds(130);
        var sx = new DoubleAnimation(target, dur) { EasingFunction = DefaultEaseOut };
        var sy = new DoubleAnimation(target, dur) { EasingFunction = DefaultEaseOut };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, sy);
    }

    public static void AnimateHeightToggle(FrameworkElement element, double expandedHeight, bool show, double ms = 220)
    {
        element.BeginAnimation(FrameworkElement.HeightProperty, null);
        element.BeginAnimation(UIElement.OpacityProperty, null);

        if (!MotionSettings.IsMotionEnabled())
        {
            element.Height = expandedHeight;
            element.Opacity = 1;
            element.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        element.ClipToBounds = true;
        var dur = TimeSpan.FromMilliseconds(ms);
        if (show)
        {
            double startH = element.Visibility == Visibility.Visible && element.ActualHeight > 0 ? element.ActualHeight : 0;
            double startO = element.Visibility == Visibility.Visible ? element.Opacity : 0;
            element.Height = startH;
            element.Opacity = startO;
            element.Visibility = Visibility.Visible;
            var hAnim = new DoubleAnimation(startH, expandedHeight, dur) { EasingFunction = DefaultEaseOut };
            var oAnim = new DoubleAnimation(startO, 1, dur) { EasingFunction = DefaultEaseOut };
            hAnim.Completed += (_, _) =>
            {
                if (element.Visibility != Visibility.Visible) return;
                element.BeginAnimation(FrameworkElement.HeightProperty, null);
                element.Height = expandedHeight;
                element.Opacity = 1;
            };
            element.BeginAnimation(FrameworkElement.HeightProperty, hAnim);
            element.BeginAnimation(UIElement.OpacityProperty, oAnim);
        }
        else
        {
            if (element.Visibility != Visibility.Visible)
                return;
            double startH = element.ActualHeight > 0 ? element.ActualHeight : expandedHeight;
            var hAnim = new DoubleAnimation(startH, 0, dur) { EasingFunction = DefaultEaseOut };
            var oAnim = new DoubleAnimation(element.Opacity, 0, dur) { EasingFunction = DefaultEaseOut };
            hAnim.Completed += (_, _) =>
            {
                element.Visibility = Visibility.Collapsed;
                element.BeginAnimation(FrameworkElement.HeightProperty, null);
                element.BeginAnimation(UIElement.OpacityProperty, null);
                element.Height = expandedHeight;
                element.Opacity = 1;
            };
            element.BeginAnimation(FrameworkElement.HeightProperty, hAnim);
            element.BeginAnimation(UIElement.OpacityProperty, oAnim);
        }
    }

    public static void AnimateMargin(FrameworkElement element, Thickness targetMargin, double ms = 200)
    {
        if (!MotionSettings.IsMotionEnabled())
        {
            element.BeginAnimation(FrameworkElement.MarginProperty, null);
            element.Margin = targetMargin;
            return;
        }

        if (element.Margin == targetMargin)
            return;

        var anim = new ThicknessAnimation(element.Margin, targetMargin, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = DefaultEaseOut,
            FillBehavior = FillBehavior.Stop
        };
        element.Margin = targetMargin;
        element.BeginAnimation(FrameworkElement.MarginProperty, anim);
    }
}

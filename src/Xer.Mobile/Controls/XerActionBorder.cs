namespace Xer.Mobile.Controls;

/// <summary>Native long press plus a visible menu button give touch and assistive users the same actions.</summary>
public sealed class XerActionBorder : Border
{
    public event EventHandler? LongPressed;
#if ANDROID
    private global::Android.Views.View? _native;
    public XerActionBorder()
    {
        HandlerChanged += (_, _) => Attach();
        HandlerChanging += (_, _) => Detach();
        Unloaded += (_, _) => Detach();
        Loaded += (_, _) => Attach();
    }
    private void Attach()
    {
        Detach();
        if (Handler?.PlatformView is not global::Android.Views.View native) return;
        _native = native;
        native.LongClickable = true;
        native.LongClick += OnLongClick;
    }
    private void Detach()
    {
        if (_native != null) _native.LongClick -= OnLongClick;
        _native = null;
    }
    private void OnLongClick(object? sender, global::Android.Views.View.LongClickEventArgs e)
    {
        e.Handled = true;
        LongPressed?.Invoke(this, EventArgs.Empty);
    }
#endif
}

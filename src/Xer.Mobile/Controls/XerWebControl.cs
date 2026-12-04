using Xer.Mobile.Services;

namespace Xer.Mobile.Controls;

/// <summary>
/// Cross-platform MAUI placeholder control backed by Android WebView tabs on Android.
/// </summary>
public sealed class XerWebControl : View
{
    public static readonly BindableProperty StateProperty = BindableProperty.Create(
        nameof(State),
        typeof(MobileBrowserState),
        typeof(XerWebControl));

    public MobileBrowserState? State
    {
        get => (MobileBrowserState?)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public event EventHandler<string>? StatusToast;

    internal void RaiseStatusToast(string message) => StatusToast?.Invoke(this, message);
}

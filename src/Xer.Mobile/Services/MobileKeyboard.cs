namespace Xer.Mobile.Services;

internal static class MobileKeyboard
{
    public static void Dismiss(VisualElement? input = null)
    {
        input?.Unfocus();
#if ANDROID
        var activity = Platform.CurrentActivity;
        var focused = activity?.CurrentFocus;
        var token = focused?.WindowToken ?? activity?.Window?.DecorView?.WindowToken;
        if (activity?.GetSystemService(global::Android.Content.Context.InputMethodService) is global::Android.Views.InputMethods.InputMethodManager manager && token != null)
            manager.HideSoftInputFromWindow(token, global::Android.Views.InputMethods.HideSoftInputFlags.None);
        focused?.ClearFocus();
#endif
    }
}

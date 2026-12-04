using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Xer.Mobile.Services;

namespace Xer.Mobile;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTask,
    WindowSoftInputMode = Android.Views.SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    private TaskCompletionSource<bool>? _vaultConfirmation;
    private const int VaultConfirmationRequest = 4301;

    public Task<bool> ConfirmVaultAccessAsync()
    {
        if (_vaultConfirmation != null) return _vaultConfirmation.Task;
        var keyguard = GetSystemService(KeyguardService) as KeyguardManager;
        if (keyguard?.IsDeviceSecure != true) return Task.FromResult(false);
#pragma warning disable CS0618, CA1422
        var intent = keyguard.CreateConfirmDeviceCredentialIntent("Unlock Xer Vault", "Confirm your Android screen lock to access saved logins.");
#pragma warning restore CS0618, CA1422
        if (intent == null) return Task.FromResult(false);
        _vaultConfirmation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try { StartActivityForResult(intent, VaultConfirmationRequest); }
        catch (global::Android.Content.ActivityNotFoundException)
        {
            _vaultConfirmation.TrySetResult(false);
            _vaultConfirmation = null;
            return Task.FromResult(false);
        }
        return _vaultConfirmation.Task;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, global::Android.Content.Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != VaultConfirmationRequest) return;
        var confirmation = _vaultConfirmation;
        _vaultConfirmation = null;
        confirmation?.TrySetResult(resultCode == Result.Ok);
    }

    protected override void OnPause()
    {
        LibraryPage.ActiveVault?.LockVault();
        base.OnPause();
    }

    public override void OnTrimMemory(TrimMemory level)
    {
        base.OnTrimMemory(level);
        if (level >= TrimMemory.RunningLow && Microsoft.Maui.Controls.Application.Current is App app)
            app.BrowserState.Previews.ClearImages();
    }

    protected override void OnDestroy()
    {
        _vaultConfirmation?.TrySetResult(false);
        _vaultConfirmation = null;
        base.OnDestroy();
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetTheme(Resource.Style.Xer_MainTheme);
        Window?.SetBackgroundDrawableResource(global::Android.Resource.Color.Black);
        XerThemeManager.ApplySystemBars(XerThemeManager.IsDarkTheme);
    }

    protected override void OnResume()
    {
        base.OnResume();
        XerThemeManager.ApplySystemBars(XerThemeManager.IsDarkTheme);
        if (AndroidAppUpdateService.Current is { } updates) _ = updates.ReconcileAsync();
        if (Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()?.Page is NavigationPage nav && nav.CurrentPage is HistoryPage history)
            history.RefreshOnResume();
    }
}

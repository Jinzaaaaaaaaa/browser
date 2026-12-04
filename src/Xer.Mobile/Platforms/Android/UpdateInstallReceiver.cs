using Android.App;
using Android.Content;
using Android.Content.PM;
using Xer.Mobile.Services;

namespace Xer.Mobile.Platforms.Android;

[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class UpdateInstallReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null || intent == null) return;
        int status = intent.GetIntExtra(PackageInstaller.ExtraStatus, int.MinValue);
        if (status == (int)PackageInstallStatus.PendingUserAction)
        {
            Intent? confirmation;
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                confirmation = intent.GetParcelableExtra(Intent.ExtraIntent, Java.Lang.Class.FromType(typeof(Intent))) as Intent;
            else
            {
#pragma warning disable CS0618, CA1422
                confirmation = intent.GetParcelableExtra(Intent.ExtraIntent) as Intent;
#pragma warning restore CS0618, CA1422
            }
            if (confirmation == null) { AndroidAppUpdateService.Current?.InstallationResult((int)PackageInstallStatus.Failure); return; }
            confirmation.AddFlags(ActivityFlags.NewTask);
            try { context.StartActivity(confirmation); }
            catch (Java.Lang.Exception) { AndroidAppUpdateService.Current?.InstallationResult((int)PackageInstallStatus.Failure); }
            return;
        }
        AndroidAppUpdateService.Current?.InstallationResult(status);
    }
}

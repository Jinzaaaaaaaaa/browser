using Xer.Mobile.Controls;
using Xer.Mobile.Services;

namespace Xer.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureMauiHandlers(handlers =>
            {
#if ANDROID
                handlers.AddHandler(typeof(XerWebControl), typeof(Platforms.Android.XerWebViewHandler));
#endif
            });

        builder.Services.AddSingleton<MobileBrowserState>();
        builder.Services.AddSingleton<MainPage>();
        return builder.Build();
    }
}

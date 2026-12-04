using Microsoft.Maui.Handlers;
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

#if ANDROID
        // Remove native Android EditText underline so custom Borders own focus styling.
        EntryHandler.Mapper.AppendToMapping("XerNoUnderline", (handler, _) =>
        {
            handler.PlatformView.Background = null;
            handler.PlatformView.SetBackgroundColor(global::Android.Graphics.Color.Transparent);
            handler.PlatformView.SetPadding(0, 0, 0, 0);
        });
#endif

        builder.Services.AddSingleton<MobileBrowserState>();
        builder.Services.AddSingleton<MainPage>();
        return builder.Build();
    }
}

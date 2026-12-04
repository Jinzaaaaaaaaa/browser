using Xer.Mobile.Services;

namespace Xer.Mobile;

public partial class App : Application
{
    public MobileBrowserState BrowserState { get; }

    public App(MobileBrowserState browserState)
    {
        InitializeComponent();
        BrowserState = browserState;
        XerThemeManager.ApplyTheme("Dark");
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var navPage = new NavigationPage(new MainPage(BrowserState))
        {
            BackgroundColor = XerThemeManager.GetColor("BgCanvasColor", "#000000"),
            BarBackgroundColor = XerThemeManager.GetColor("BgSidebarColor", "#0A0A0A"),
            BarTextColor = XerThemeManager.GetColor("TextPrimaryColor", "#FAFAFA")
        };
        return new Window(navPage);
    }
}

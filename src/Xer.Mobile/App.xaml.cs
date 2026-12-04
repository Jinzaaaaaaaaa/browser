using Xer.Mobile.Services;

namespace Xer.Mobile;

public partial class App : Application
{
    public MobileBrowserState BrowserState { get; }

    public App(MobileBrowserState browserState)
    {
        InitializeComponent();
        BrowserState = browserState;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        return new Window(new NavigationPage(new MainPage(BrowserState))
        {
            BarBackgroundColor = Color.FromArgb("#161B22"),
            BarTextColor = Color.FromArgb("#F0F6FC")
        });
    }
}

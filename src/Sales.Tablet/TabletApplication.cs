using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebView.Maui;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet;

/// <summary>Shows the screens of Sales.Tablet.Core in one window that they fill.</summary>
public sealed class TabletApplication(TabletDay day) : Application
{
    protected override Window CreateWindow(IActivationState? activationState)
    {
        var screens = new BlazorWebView { HostPage = "wwwroot/index.html" };
        screens.RootComponents.Add(new RootComponent { Selector = "#app", ComponentType = typeof(Core.App) });

        // Puts the title of each screen in the page's head.
        screens.RootComponents.Add(new RootComponent { Selector = "head::after", ComponentType = typeof(HeadOutlet) });

        // The screens keep clear of the clock and the navigation buttons.
        var window = new Window(new ContentPage
        {
            Content = screens, SafeAreaEdges = SafeAreaEdges.All, BackgroundColor = Colors.White
        });
        window.Resumed += async (_, _) => await day.CheckWindowAsync();
        return window;
    }
}

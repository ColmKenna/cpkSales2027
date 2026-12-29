using System.Globalization;
using System.Reflection;
using IBrowser = Duende.IdentityModel.OidcClient.Browser.IBrowser;
using Sales.Tablet.Core;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        // Prices are in euros and dates are Irish, whatever country the tablet itself is set to.
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("en-IE");

        MauiAppBuilder builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<TabletApplication>();
        builder.Services.AddMauiBlazorWebView();
#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
#endif

        builder.Services.AddSingleton<ITabletSecrets, DeviceSecrets>();
        builder.Services.AddSingleton<IBrowser, DeviceBrowser>();
        builder.Services.AddSingleton<ITabletDevice, TabletDevice>();
        builder.Services.AddTablet(
            new TabletSettings(
                Address("IdentityServerAddress"), Address("SalesApiAddress"), Address("WebsiteAddress"),
                FileSystem.AppDataDirectory),
            CreateHandler());
        return builder.Build();
    }

    /// <summary>Reads an address that the project file put in the app.</summary>
    private static Uri Address(string name) => new(
        typeof(MauiProgram).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == name).Value!);

    private static HttpClientHandler CreateHandler()
    {
        var handler = new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All };
#if DEBUG
        // Android does not trust the development certificate of a server on the developer's own PC, which a tablet on a
        // USB cable reaches as localhost. A Release app has no such exception.
        handler.ServerCertificateCustomValidationCallback = (request, _, _, errors) =>
            errors == System.Net.Security.SslPolicyErrors.None || request.RequestUri?.Host == "localhost";
#endif
        return handler;
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core;

public static class TabletServices
{
    /// <summary>
    ///     Registers what the app needs besides the device's own parts: <see cref="ITabletSecrets" />,
    ///     <see cref="ITabletDevice" /> and the browser that reps sign in with.
    /// </summary>
    /// <param name="handler">Sends every request.</param>
    public static IServiceCollection AddTablet(
        this IServiceCollection services, TabletSettings settings, HttpMessageHandler handler)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(settings);
        services.AddSingleton(handler);
        services.AddSingleton(new HttpClient(handler, disposeHandler: false));
        services.AddSingleton<SessionStore>();
        services.AddSingleton<SnapshotFiles>();
        services.AddSingleton<SnapshotClient>();
        services.AddSingleton<SignInClient>();
        services.AddSingleton<CallFiles>();
        services.AddSingleton<CallBook>();
        services.AddSingleton<CallUploads>();
        services.AddSingleton<TabletDay>();
        return services;
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Orders;
using Sales.Tablet.Core.Work;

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
        services.AddSingleton(new WorkFiles<CapturedCall>(settings, "calls", TabletJson.Default.CapturedCall));
        services.AddSingleton(new WorkFiles<CapturedOrder>(settings, "orders", TabletJson.Default.CapturedOrder));
        services.AddSingleton<CallBook>();
        services.AddSingleton<OrderBook>();
        services.AddSingleton<WorkUploads>();
        services.AddSingleton<TabletDay>();
        return services;
    }
}

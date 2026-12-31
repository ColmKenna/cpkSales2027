using Duende.IdentityServer.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

internal static class ServiceCollectionTestExtensions
{
    /// <summary>
    ///     Removes a context with its options and pool, so that a test host can register its own. The pool
    ///     types are internal to EF Core, which is why they are matched by name.
    /// </summary>
    internal static void RemoveDbContext<TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        var descriptors = services.Where(d =>
                d.ServiceType == typeof(TContext)
                || d.ServiceType == typeof(DbContextOptions<TContext>)
                || d.ServiceType == typeof(IConfigureOptions<DbContextOptions<TContext>>)
                || (d.ServiceType.IsGenericType
                    && d.ServiceType.Name.StartsWith("IDbContextPool", StringComparison.Ordinal)
                    && d.ServiceType.GenericTypeArguments[0] == typeof(TContext)))
            .ToList();

        foreach (ServiceDescriptor descriptor in descriptors) services.Remove(descriptor);
    }

    /// <summary>
    ///     Removes the background service that Duende registers while <c>EnableTokenCleanup</c> is on. It throws
    ///     "Not started. Call Start first." when WebApplicationFactory stops a host in which it is not running,
    ///     which fails whichever test or collection owns the factory, and only sometimes. Production wants the
    ///     service running; the tests only need the option to still read as enabled.
    /// </summary>
    internal static void RemoveTokenCleanupHost(this IServiceCollection services)
    {
        foreach (ServiceDescriptor descriptor in services
                     .Where(d => d.ServiceType == typeof(IHostedService)
                                 && d.ImplementationType?.Name == "TokenCleanupHost")
                     .ToList())
            services.Remove(descriptor);
    }

    /// <summary>
    ///     A new server waits five seconds after it creates its first signing key, in case other servers create one at
    ///     the same time. A test has only one server.
    /// </summary>
    internal static void SkipSigningKeyDelay(this IServiceCollection services) =>
        services.Configure<IdentityServerOptions>(options =>
            options.KeyManagement.InitializationSynchronizationDelay = TimeSpan.Zero);
}

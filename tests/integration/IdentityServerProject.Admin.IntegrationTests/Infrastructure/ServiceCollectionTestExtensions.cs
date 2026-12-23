using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
}

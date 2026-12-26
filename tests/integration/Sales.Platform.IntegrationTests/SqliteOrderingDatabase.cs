using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Platform.IntegrationTests;

/// <summary>
///     Gives a sample API host its own in-memory SQLite database that holds the sample catalog. The
///     migrations and startup checks are covered against SQL Server in <see cref="OrderingSqlServerTests" />.
/// </summary>
internal static class SqliteOrderingDatabase
{
    /// <summary>Does nothing for a host that has no <see cref="OrderingDbContext" />.</summary>
    public static IWebHostBuilder UseSqliteOrderingDatabase(this IWebHostBuilder builder) =>
        builder.ConfigureTestServices(services =>
        {
            if (services.All(service => service.ServiceType != typeof(OrderingDbContext)))
                return;

            string connectionString = $"Data Source=ordering-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";

            services.RemoveAll<OrderingDbContext>();
            services.AddScoped(_ => new OrderingDbContext(
                new DbContextOptionsBuilder<OrderingDbContext>().UseSqlite(connectionString).Options));

            services.Remove(services.Single(service => service.ImplementationType == typeof(OrderingDatabaseInitializer)));

            // A shared in-memory database refuses a request while another connection writes, so tests accept orders,
            // start scheduled prices and generate visits due themselves. The services have their own tests.
            services.Remove(services.Single(service => service.ImplementationType == typeof(OrderAcceptanceService)));
            services.Remove(services.Single(service => service.ImplementationType == typeof(ScheduledPriceService)));
            services.Remove(services.Single(service => service.ImplementationType == typeof(VisitDueService)));
            services.AddHostedService(provider => new Initializer(
                provider.GetRequiredService<IServiceScopeFactory>(),
                connectionString));
        });

    private sealed class Initializer(IServiceScopeFactory scopeFactory, string connectionString)
        : IHostedService, IDisposable
    {
        // The in-memory database lasts for as long as one connection to it is open.
        private readonly SqliteConnection _connection = new(connectionString);

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            await _connection.OpenAsync(cancellationToken);
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            await db.Database.EnsureCreatedAsync(cancellationToken);
            await SampleCatalog.SeedAsync(db, cancellationToken);
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Dispose() => _connection.Dispose();
    }
}

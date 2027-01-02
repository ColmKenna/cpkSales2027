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
using Sales.Platform.IntegrationTests.SqlServer;

namespace Sales.Platform.IntegrationTests;

/// <summary>
///     The in-memory SQLite database of a sample API host. It holds the sample catalog. The migrations and startup checks
///     are covered against SQL Server in <see cref="OrderingSqlServerTestBase" />.
/// </summary>
internal sealed class SqliteOrderingDatabase : IHostedService, IDisposable
{
    // The in-memory database lasts for as long as one connection to it is open.
    private SqliteConnection? _connection;

    /// <summary>Gives the host a new database. Starting a host takes seconds, and this takes milliseconds.</summary>
    public async Task ResetAsync()
    {
        var connection = new SqliteConnection($"Data Source=ordering-{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        await OrderingSqliteTemplate.CopyToAsync(connection);
        Close(Interlocked.Exchange(ref _connection, connection));
    }

    public OrderingDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<OrderingDbContext>().UseSqlite(_connection!.ConnectionString).Options);

    public Task StartAsync(CancellationToken cancellationToken) => ResetAsync();

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose() => Close(Interlocked.Exchange(ref _connection, null));

    private static void Close(SqliteConnection? connection)
    {
        if (connection is null)
            return;

        // Connections that wait to be used again would keep the database in memory.
        SqliteConnection.ClearPool(connection);
        connection.Dispose();
    }
}

internal static class SqliteOrderingDatabaseExtensions
{
    /// <summary>
    ///     Gives a sample API host a <see cref="SqliteOrderingDatabase" />. Does nothing for a host that has no
    ///     <see cref="OrderingDbContext" />.
    /// </summary>
    public static IWebHostBuilder UseSqliteOrderingDatabase(this IWebHostBuilder builder) =>
        builder.ConfigureTestServices(services =>
        {
            if (services.All(service => service.ServiceType != typeof(OrderingDbContext)))
                return;

            services.RemoveAll<OrderingDbContext>();
            services.AddSingleton<SqliteOrderingDatabase>();
            services.AddScoped(provider => provider.GetRequiredService<SqliteOrderingDatabase>().CreateContext());

            services.Remove(services.Single(service => service.ImplementationType == typeof(OrderingDatabaseInitializer)));

            // A shared in-memory database refuses a request while another connection writes, so tests accept orders,
            // start scheduled prices and generate visits due themselves. The services have their own tests.
            services.Remove(services.Single(service => service.ImplementationType == typeof(OrderAcceptanceService)));
            services.Remove(services.Single(service => service.ImplementationType == typeof(ScheduledPriceService)));
            services.Remove(services.Single(service => service.ImplementationType == typeof(VisitDueService)));
            services.AddHostedService(provider => provider.GetRequiredService<SqliteOrderingDatabase>());
        });
}

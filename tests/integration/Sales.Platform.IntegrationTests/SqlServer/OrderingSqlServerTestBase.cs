using System.Data.Common;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Sales.Api;
using Sales.Api.Data;

namespace Sales.Platform.IntegrationTests.SqlServer;

/// <summary>
///     Tests of what SQLite cannot show: the committed migrations, SQL Server's text comparison and query plans,
///     concurrent requests, and data that outlives the application. Each test has a database of its own. Anything that
///     SQLite can show belongs in <c>Sales.Api.UnitTests</c>, where it runs in milliseconds.
/// </summary>
/// <remarks>
///     The tests of one class run one after another, and the classes run side by side. Put a new test in the class for its
///     area, and divide a class that grows much longer than the others.
/// </remarks>
[Trait("Category", "SqlServer")]
public abstract class OrderingSqlServerTestBase(OrderingSqlServer sqlServer) : IAsyncLifetime
{
    private protected static readonly DateTimeOffset FixedUtcNow = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private readonly string _database = $"Ordering_{Guid.NewGuid():N}";
    private protected string _connectionString = null!;

    public async ValueTask InitializeAsync() => _connectionString = await sqlServer.ConnectionStringForAsync(_database);

    public async ValueTask DisposeAsync()
    {
        await using OrderingDbContext db = CreateContext();
        await db.Database.EnsureDeletedAsync();
        GC.SuppressFinalize(this);
    }

    private protected OrderingDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<OrderingDbContext>().UseSqlServer(_connectionString).Options);

    private protected OrderingDbContext CreateRetryingContext() =>
        new(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
            .Options);

    /// <summary>Creates the test's database with every migration. A test of one migration runs the migrations itself.</summary>
    private protected Task MigrateAsync() => sqlServer.CreateMigratedDatabaseAsync(_database);

    private protected WebApplicationFactory<SalesApiEntryPoint> CreateFactory(string environment) =>
        new WebApplicationFactory<SalesApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("AllowedHosts", "localhost");
            builder.UseSetting("ConnectionStrings:OrderingDb", _connectionString);
            builder.UseSetting("OrderCutOff:Time", TestCutOff.FarAwayTime());
            builder.UseTestAuthentication();
        });

    private protected static HttpClient CreateClient(WebApplicationFactory<SalesApiEntryPoint> factory, string identity)
    {
        HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(TestAuthHandler.SchemeName, identity);
        return client;
    }
}

/// <summary>Tests with a time limit. They run by themselves, after the others.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimedTestsCollection
{
    public const string Name = "Timed";
}

internal sealed class SqlCommandRecorder : DbCommandInterceptor
{
    public List<string> Commands { get; } = [];

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Commands.Add(command.CommandText);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Commands.Add(command.CommandText);
        return ValueTask.FromResult(result);
    }
}

using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

[assembly: AssemblyFixture(typeof(AdminSqlServer))]

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

/// <summary>
///     One SQL Server for every test class that needs it. The container starts with the first of those tests, so a run
///     without them needs no Docker. CI can provide a server through TASK_SQLSERVER_CONNECTION_STRING_TEMPLATE instead.
/// </summary>
/// <remarks>
///     A class that creates its own databases takes this fixture, and runs beside the others. A class that needs the
///     application on SQL Server joins <see cref="Task02SqlServerCollection" />, whose classes take turns.
/// </remarks>
public sealed class AdminSqlServer : IAsyncDisposable
{
    private readonly string? _existingServer = Environment.GetEnvironmentVariable("TASK_SQLSERVER_CONNECTION_STRING_TEMPLATE");
    private readonly Lazy<Task<MsSqlContainer>> _container = new(SqlServerContainer.StartAsync);

    /// <summary>Returns a connection string that contains the <c>{database}</c> placeholder.</summary>
    public async Task<string> GetConnectionStringTemplateAsync()
    {
        if (!string.IsNullOrWhiteSpace(_existingServer))
        {
            return _existingServer.Contains("{database}", StringComparison.Ordinal)
                ? _existingServer
                : throw new InvalidOperationException(
                    "TASK_SQLSERVER_CONNECTION_STRING_TEMPLATE must contain the {database} placeholder.");
        }

        MsSqlContainer container = await _container.Value;
        return new SqlConnectionStringBuilder(container.GetConnectionString())
        {
            InitialCatalog = "{database}",
            TrustServerCertificate = true,
            MultipleActiveResultSets = true
        }.ConnectionString;
    }

    public async Task<string> BuildConnectionStringAsync(string database) =>
        (await GetConnectionStringTemplateAsync()).Replace("{database}", database, StringComparison.Ordinal);

    public async ValueTask DisposeAsync()
    {
        if (_container.IsValueCreated)
            await (await _container.Value).DisposeAsync();
    }
}

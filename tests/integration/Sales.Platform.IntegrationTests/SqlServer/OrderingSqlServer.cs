using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Platform.IntegrationTests.SqlServer;
using Testcontainers.MsSql;

[assembly: AssemblyFixture(typeof(OrderingSqlServer))]

namespace Sales.Platform.IntegrationTests.SqlServer;

/// <summary>
///     One SQL Server for every test class that needs it. The container starts with the first of those tests, so a run
///     without them needs no Docker. Set <c>TASK_SQLSERVER_CONNECTION_STRING_TEMPLATE</c>, with a <c>{database}</c>
///     placeholder, to use an existing server instead.
/// </summary>
/// <remarks>
///     Running every migration takes seconds, so the container runs them once and each test restores a backup of the
///     result. An existing server runs them for each test, because its disk isn't ours to leave a backup on.
/// </remarks>
public sealed class OrderingSqlServer : IAsyncDisposable
{
    private const string Migrated = "Ordering_Migrated";
    private const string BackupFile = Migrated + ".bak";

    private readonly string? _existingServer = Environment.GetEnvironmentVariable("TASK_SQLSERVER_CONNECTION_STRING_TEMPLATE");
    private readonly Lazy<Task<MsSqlContainer>> _container = new(SqlServerContainer.StartAsync);
    private readonly Lazy<Task<string>> _dataFolder;

    public OrderingSqlServer() => _dataFolder = new Lazy<Task<string>>(BackUpMigratedDatabaseAsync);

    private bool HasExistingServer => !string.IsNullOrWhiteSpace(_existingServer);

    public async Task<string> ConnectionStringForAsync(string database)
    {
        if (HasExistingServer)
            return _existingServer!.Replace("{database}", database, StringComparison.Ordinal);

        MsSqlContainer container = await _container.Value;
        return new SqlConnectionStringBuilder(container.GetConnectionString())
        {
            InitialCatalog = database,
            TrustServerCertificate = true,
            // Otherwise a test that finds no database is told so again for seconds after it has created one.
            PoolBlockingPeriod = PoolBlockingPeriod.NeverBlock
        }.ConnectionString;
    }

    /// <summary>Creates a database that has had every migration.</summary>
    public async Task CreateMigratedDatabaseAsync(string database)
    {
        if (HasExistingServer)
        {
            await MigrateAsync(database);
            return;
        }

        string folder = await _dataFolder.Value;
        await ExecuteOnServerAsync($"""
            RESTORE DATABASE [{database}] FROM DISK = N'{BackupFile}' WITH
                MOVE N'{Migrated}' TO N'{folder}{database}.mdf',
                MOVE N'{Migrated}_log' TO N'{folder}{database}_log.ldf';
            """);
    }

    public async ValueTask DisposeAsync()
    {
        if (_container.IsValueCreated)
            await (await _container.Value).DisposeAsync();
    }

    /// <summary>Returns the folder that the server keeps its databases in.</summary>
    private async Task<string> BackUpMigratedDatabaseAsync()
    {
        await MigrateAsync(Migrated);
        return (string)(await ExecuteOnServerAsync($"""
            BACKUP DATABASE [{Migrated}] TO DISK = N'{BackupFile}' WITH INIT;
            SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(260));
            """))!;
    }

    private async Task MigrateAsync(string database)
    {
        await using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>()
            .UseSqlServer(await ConnectionStringForAsync(database)).Options);
        await db.Database.MigrateAsync();
    }

    private async Task<object?> ExecuteOnServerAsync(string sql)
    {
        await using var connection = new SqlConnection(await ConnectionStringForAsync("master"));
        await connection.OpenAsync();
        await using SqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        return await command.ExecuteScalarAsync();
    }
}

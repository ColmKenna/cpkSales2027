using System.Data;
using System.Diagnostics;
using System.Xml.Linq;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Grants;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Grants;

[Collection(Task02SqlServerCollection.Name)]
[Trait("Category", "SqlServer")]
public sealed class GrantListSqlServerPerformanceTests(
    Task02SqlServerFactory factory,
    ITestOutputHelper output)
{
    private const string BaselineMigrationId = "20260812232913_InitialDuendeOperational";
    private const string CoveringIndexName = "IX_PersistedGrants_CreationTime_Covering";
    private const int PayloadLength = 65_536;
    private const int DefaultSeededRowCount = 500;

    private readonly Task02SqlServerFactory _factory = factory;
    private readonly ITestOutputHelper _output = output;

    [Fact]
    public async Task Should_EliminateSortAndKeyLookupAndReduceLogicalReads_When_GetGrantsAfterCoveringIndexMigration()
    {
        int rowCount = ResolveRowCount();
        string databaseName = $"GrantIndexPerf_{Guid.NewGuid():N}";
        string connectionString = _factory.BuildConnectionString(databaseName);

        using ServiceProvider operationalProvider = CreateStoreOptionsProvider(new OperationalStoreOptions());
        using ServiceProvider configurationProvider = CreateStoreOptionsProvider(new ConfigurationStoreOptions());

        DbContextOptions<PersistedGrantDbContext> operationalOptions =
            new DbContextOptionsBuilder<PersistedGrantDbContext>()
                .UseApplicationServiceProvider(operationalProvider)
                .UseSqlServer(connectionString, sql => sql.MigrationsAssembly(typeof(Program).Assembly.FullName))
                .Options;

        await using var migrationContext = new PersistedGrantDbContext(operationalOptions);
        try
        {
            await migrationContext.GetService<IMigrator>().MigrateAsync(BaselineMigrationId);
            await BulkSeedLargePersistedGrantsAsync(connectionString, rowCount);
            await UpdateStatisticsAsync(connectionString);

            MeasurementResult before = await MeasureGetGrantsPageAsync(
                connectionString,
                _factory.ConfigurationConnectionString,
                operationalProvider,
                configurationProvider);

            await migrationContext.Database.MigrateAsync();
            Assert.Empty(await migrationContext.Database.GetPendingMigrationsAsync());
            await UpdateStatisticsAsync(connectionString);

            MeasurementResult after = await MeasureGetGrantsPageAsync(
                connectionString,
                _factory.ConfigurationConnectionString,
                operationalProvider,
                configurationProvider);

            _output.WriteLine($"Seeded rows: {rowCount} (each Data payload: {PayloadLength} chars)");
            _output.WriteLine(
                $"BEFORE migration: totalLogicalReads={before.TotalLogicalReads}, pageLogicalReads={before.PageQueryLogicalReads}, elapsedMs={before.ElapsedMilliseconds:F2}, hasSort={before.HasSortOperator}, hasKeyLookup={before.HasKeyLookupOperator}, usesCoveringIndex={before.UsesCoveringIndex}");
            _output.WriteLine(
                $"AFTER  migration: totalLogicalReads={after.TotalLogicalReads}, pageLogicalReads={after.PageQueryLogicalReads}, elapsedMs={after.ElapsedMilliseconds:F2}, hasSort={after.HasSortOperator}, hasKeyLookup={after.HasKeyLookupOperator}, usesCoveringIndex={after.UsesCoveringIndex}");

            Assert.Equal(rowCount, before.Result.TotalCount);
            Assert.Equal(rowCount, after.Result.TotalCount);
            Assert.Equal(
                before.Result.Items.Select(i => i.Key.Value).ToArray(),
                after.Result.Items.Select(i => i.Key.Value).ToArray());

            Assert.False(before.UsesCoveringIndex);
            Assert.True(after.UsesCoveringIndex,
                $"Expected SQL Server plan to use {CoveringIndexName}. Plan XML:\n{after.ShowPlanXml}");
            Assert.True(after.IsCoveringIndexOrderedScan,
                $"Expected ordered scan of {CoveringIndexName}. Plan XML:\n{after.ShowPlanXml}");
            Assert.False(after.HasSortOperator,
                $"Expected no Sort operator after migration. Plan XML:\n{after.ShowPlanXml}");
            Assert.False(after.HasKeyLookupOperator,
                $"Expected no Key Lookup operator after migration. Plan XML:\n{after.ShowPlanXml}");
            Assert.True(
                after.PageQueryLogicalReads < before.PageQueryLogicalReads,
                $"Expected page query logical reads to drop after migration (before={before.PageQueryLogicalReads}, after={after.PageQueryLogicalReads}).");
            Assert.True(
                after.TotalLogicalReads < before.TotalLogicalReads,
                $"Expected total logical reads to drop after migration (before={before.TotalLogicalReads}, after={after.TotalLogicalReads}).");
        }
        finally
        {
            await migrationContext.Database.EnsureDeletedAsync();
        }
    }

    private static int ResolveRowCount()
    {
        string? raw = Environment.GetEnvironmentVariable("GRANT_BENCHMARK_ROW_COUNT");
        return int.TryParse(raw, out int parsed) && parsed >= 100 ? parsed : DefaultSeededRowCount;
    }

    private static async Task BulkSeedLargePersistedGrantsAsync(string connectionString, int rowCount)
    {
        string payload = new('x', PayloadLength);
        DateTime baseTime = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);

        using var table = new DataTable();
        table.Columns.Add("Key", typeof(string));
        table.Columns.Add("Type", typeof(string));
        table.Columns.Add("SubjectId", typeof(string));
        table.Columns.Add("SessionId", typeof(string));
        table.Columns.Add("ClientId", typeof(string));
        table.Columns.Add("Description", typeof(string));
        table.Columns.Add("CreationTime", typeof(DateTime));
        table.Columns.Add("Expiration", typeof(DateTime));
        table.Columns.Add("ConsumedTime", typeof(DateTime));
        table.Columns.Add("Data", typeof(string));

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        using var bulkCopy = new SqlBulkCopy(connection)
        {
            DestinationTableName = "dbo.PersistedGrants",
            BatchSize = 500,
            BulkCopyTimeout = 300
        };

        foreach (DataColumn col in table.Columns)
            bulkCopy.ColumnMappings.Add(col.ColumnName, col.ColumnName);

        const int chunkSize = 500;
        for (int i = 0; i < rowCount; i++)
        {
            DateTime created = baseTime.AddSeconds(i / 2); // Intentional pairs with identical CreationTime
            table.Rows.Add(
                $"grant-key-{i:D6}",
                "refresh_token",
                $"user-{i % 50:D3}",
                $"session-{i % 100:D3}",
                $"client-{i % 5:D2}",
                $"Grant description {i}",
                created,
                created.AddDays(30),
                DBNull.Value,
                payload);

            if (table.Rows.Count >= chunkSize || i == rowCount - 1)
            {
                await bulkCopy.WriteToServerAsync(table);
                table.Clear();
            }
        }
    }

    private static async Task UpdateStatisticsAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("UPDATE STATISTICS dbo.PersistedGrants WITH FULLSCAN;", connection)
        {
            CommandTimeout = 180
        };
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<MeasurementResult> MeasureGetGrantsPageAsync(
        string operationalConnectionString,
        string configurationConnectionString,
        ServiceProvider operationalProvider,
        ServiceProvider configurationProvider)
    {
        var capture = new ListQuerySqlCaptureInterceptor();

        await using var operationalConnection = new SqlConnection(operationalConnectionString);
        await operationalConnection.OpenAsync();

        DbContextOptions<PersistedGrantDbContext> operationalOptions =
            new DbContextOptionsBuilder<PersistedGrantDbContext>()
                .UseApplicationServiceProvider(operationalProvider)
                .UseSqlServer(operationalConnection)
                .AddInterceptors(capture)
                .Options;

        DbContextOptions<ConfigurationDbContext> configurationOptions =
            new DbContextOptionsBuilder<ConfigurationDbContext>()
                .UseApplicationServiceProvider(configurationProvider)
                .UseSqlServer(configurationConnectionString)
                .Options;

        await using var operationalDb = new PersistedGrantDbContext(operationalOptions);
        await using var configurationDb = new ConfigurationDbContext(configurationOptions);

        var service = new GrantListService(operationalDb, configurationDb, NoOpAuditWriter.Instance, TimeProvider.System);

        var stopwatch = Stopwatch.StartNew();
        ListResult<GrantListItem> result = await service.GetGrantsAsync(
            filter: null,
            pagination: Pagination.From(1, 25));
        stopwatch.Stop();

        long totalLogicalReads = 0;
        foreach ((string sql, IReadOnlyList<(string Name, object? Value)> parameters) in capture.Commands)
            totalLogicalReads += await MeasureReadsAsync(sql, parameters);

        (string pageSql, IReadOnlyList<(string Name, object? Value)> pageParameters) = capture.Commands
            .Last(c => c.Sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase));
        long pageQueryLogicalReads = await MeasureReadsAsync(pageSql, pageParameters);
        XDocument planDoc = await SqlServerQueryDiagnostics.CapturePlanAsync(
            operationalConnectionString, pageSql, pageParameters);

        var relOps = planDoc.Descendants(SqlServerQueryDiagnostics.ShowPlanNs + "RelOp").ToList();
        bool hasSort = relOps.Any(op =>
            string.Equals((string?)op.Attribute("PhysicalOp"), "Sort", StringComparison.OrdinalIgnoreCase)
            || string.Equals((string?)op.Attribute("LogicalOp"), "Sort", StringComparison.OrdinalIgnoreCase));
        bool hasKeyLookup = relOps.Any(op =>
            string.Equals((string?)op.Attribute("PhysicalOp"), "Key Lookup", StringComparison.OrdinalIgnoreCase)
            || string.Equals((string?)op.Attribute("LogicalOp"), "Key Lookup", StringComparison.OrdinalIgnoreCase)
            || string.Equals((string?)op.Attribute("PhysicalOp"), "RID Lookup", StringComparison.OrdinalIgnoreCase));

        var indexScans = planDoc.Descendants(SqlServerQueryDiagnostics.ShowPlanNs + "IndexScan").ToList();
        XElement? coveringScan = indexScans.FirstOrDefault(scan =>
            scan.Descendants(SqlServerQueryDiagnostics.ShowPlanNs + "Object").Any(obj =>
                string.Equals((string?)obj.Attribute("Index"), $"[{CoveringIndexName}]",
                    StringComparison.OrdinalIgnoreCase)));

        bool usesCoveringIndex = coveringScan is not null;
        string? orderedAttr = (string?)coveringScan?.Attribute("Ordered");
        bool isCoveringIndexOrderedScan =
            string.Equals(orderedAttr, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(orderedAttr, "1", StringComparison.Ordinal);

        return new MeasurementResult(
            result,
            totalLogicalReads,
            pageQueryLogicalReads,
            stopwatch.Elapsed.TotalMilliseconds,
            planDoc.ToString(),
            usesCoveringIndex,
            isCoveringIndexOrderedScan,
            hasSort,
            hasKeyLookup);

        Task<long> MeasureReadsAsync(string sql, IReadOnlyList<(string Name, object? Value)> parameters) =>
            SqlServerQueryDiagnostics.MeasureLogicalReadsAsync(
                operationalConnectionString, sql, parameters, "PersistedGrants");
    }

    private static ServiceProvider CreateStoreOptionsProvider<TOptions>(TOptions options)
        where TOptions : class
    {
        var services = new ServiceCollection();
        services.AddSingleton(options);
        return services.BuildServiceProvider();
    }

    private sealed record MeasurementResult(
        ListResult<GrantListItem> Result,
        long TotalLogicalReads,
        long PageQueryLogicalReads,
        double ElapsedMilliseconds,
        string ShowPlanXml,
        bool UsesCoveringIndex,
        bool IsCoveringIndexOrderedScan,
        bool HasSortOperator,
        bool HasKeyLookupOperator);

    private sealed class NoOpAuditWriter : IAuditWriter
    {
        public static readonly NoOpAuditWriter Instance = new();

        public Task WriteAsync(AdminAuditEvent auditEvent, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}

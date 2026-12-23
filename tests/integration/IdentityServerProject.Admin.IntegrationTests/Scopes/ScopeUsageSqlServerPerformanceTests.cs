using System.Data;
using System.Diagnostics;
using System.Xml.Linq;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Scopes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace IdentityServerProject.Admin.IntegrationTests.Scopes;

[Collection(Task02SqlServerCollection.Name)]
public sealed class ScopeUsageSqlServerPerformanceTests(Task02SqlServerFactory factory, ITestOutputHelper output)
{
    private const string BaselineMigrationId = "20260812232901_InitialDuendeConfiguration";
    private const string ScopeIndexName = "IX_ClientScopes_Scope";
    private const int ClientCount = 200;
    private const int ScopesPerClient = 100;

    private readonly ITestOutputHelper _output = output;

    [Fact]
    public async Task Should_UseIndexSeekWithoutClientsJoinAndReduceLogicalReads_When_GetClientReferenceCountsAfterScopeIndexMigration()
    {
        string databaseName = $"ScopeUsageIndexPerf_{Guid.NewGuid():N}";
        string connectionString = factory.BuildConnectionString(databaseName);

        using ServiceProvider configurationProvider = new ServiceCollection()
            .AddSingleton(new ConfigurationStoreOptions())
            .BuildServiceProvider();

        DbContextOptions<ConfigurationDbContext> migrationOptions =
            new DbContextOptionsBuilder<ConfigurationDbContext>()
                .UseApplicationServiceProvider(configurationProvider)
                .UseSqlServer(connectionString, sql => sql.MigrationsAssembly(typeof(Program).Assembly.FullName))
                .Options;

        await using var migrationContext = new ConfigurationDbContext(migrationOptions);
        try
        {
            await migrationContext.GetService<IMigrator>().MigrateAsync(BaselineMigrationId);
            string[] targetScopes = await BulkSeedClientScopesAsync(migrationContext, connectionString);
            await UpdateStatisticsAsync(connectionString);

            var scopeSet = ScopeSet.FromStrings(targetScopes);

            MeasurementResult before = await MeasureLegacyQueryAsync(
                connectionString,
                configurationProvider,
                scopeSet);

            await migrationContext.Database.MigrateAsync();
            Assert.Empty(await migrationContext.Database.GetPendingMigrationsAsync());
            await UpdateStatisticsAsync(connectionString);

            MeasurementResult after = await MeasureOptimizedServiceAsync(
                connectionString,
                configurationProvider,
                scopeSet);

            _output.WriteLine($"Seeded ClientScopes rows: {ClientCount * ScopesPerClient} ({ClientCount} clients x {ScopesPerClient} scopes)");
            _output.WriteLine(
                $"BEFORE (baseline + Clients join): logicalReads={before.TotalLogicalReads}, elapsedMs={before.ElapsedMilliseconds:F2}, seeksScopeIndex={before.SeeksScopeIndex}, touchesClientsTable={before.TouchesClientsTable}");
            _output.WriteLine(
                $"AFTER  (IX_ClientScopes_Scope + direct query): logicalReads={after.TotalLogicalReads}, elapsedMs={after.ElapsedMilliseconds:F2}, seeksScopeIndex={after.SeeksScopeIndex}, touchesClientsTable={after.TouchesClientsTable}");

            foreach (string scope in targetScopes)
            {
                ScopeName scopeName = ScopeName.Create(scope);
                Assert.Equal(before.Counts[scopeName], after.Counts[scopeName]);
            }

            Assert.Equal(3, after.Counts[ScopeName.Create(targetScopes[0])]);
            Assert.Equal(2, after.Counts[ScopeName.Create(targetScopes[1])]);
            Assert.Equal(0, after.Counts[ScopeName.Create(targetScopes[2])]);

            Assert.False(before.SeeksScopeIndex);
            Assert.True(before.TouchesClientsTable,
                $"Expected legacy query plan to reference Clients table. Plan XML:\n{before.ShowPlanXml}");

            Assert.True(after.SeeksScopeIndex,
                $"Expected SQL Server plan to perform an Index Seek on {ScopeIndexName}. Plan XML:\n{after.ShowPlanXml}");
            Assert.False(after.TouchesClientsTable,
                $"Expected optimized query plan to omit Clients table. Plan XML:\n{after.ShowPlanXml}");
            Assert.True(
                after.TotalLogicalReads < before.TotalLogicalReads,
                $"Expected logical reads to drop after migration (before={before.TotalLogicalReads}, after={after.TotalLogicalReads}).");
        }
        finally
        {
            await migrationContext.Database.EnsureDeletedAsync();
        }
    }

    private static async Task<string[]> BulkSeedClientScopesAsync(
        ConfigurationDbContext db,
        string connectionString)
    {
        const string hotScopeA = "target.scope.alpha";
        const string hotScopeB = "target.scope.beta";
        const string unusedScope = "target.scope.unused";

        var clients = new List<Duende.IdentityServer.EntityFramework.Entities.Client>(ClientCount);
        for (int c = 0; c < ClientCount; c++)
        {
            clients.Add(new Duende.IdentityServer.EntityFramework.Entities.Client
            {
                ClientId = $"perf-client-{c:D4}",
                ClientName = $"Perf Client {c:D4}",
                ProtocolType = "oidc",
                Enabled = true
            });
        }

        db.Clients.AddRange(clients);
        await db.SaveChangesAsync();
        List<int> clientIds = clients.Select(c => c.Id).ToList();

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        using var scopeTable = new DataTable();
        scopeTable.Columns.Add("Scope", typeof(string));
        scopeTable.Columns.Add("ClientId", typeof(int));

        using var bulkCopy = new SqlBulkCopy(connection)
        {
            DestinationTableName = "dbo.ClientScopes",
            BatchSize = 2000,
            BulkCopyTimeout = 300
        };
        bulkCopy.ColumnMappings.Add("Scope", "Scope");
        bulkCopy.ColumnMappings.Add("ClientId", "ClientId");

        for (int c = 0; c < clientIds.Count; c++)
        {
            int dbClientId = clientIds[c];
            for (int s = 0; s < ScopesPerClient; s++)
            {
                string scope = (c, s) switch
                {
                    (0 or 50 or 150, 0) => hotScopeA,
                    (10 or 110, 0) => hotScopeB,
                    _ => $"bulk.scope.c{c:D4}.s{s:D4}"
                };
                scopeTable.Rows.Add(scope, dbClientId);
            }

            if (scopeTable.Rows.Count >= 2000)
            {
                await bulkCopy.WriteToServerAsync(scopeTable);
                scopeTable.Clear();
            }
        }

        if (scopeTable.Rows.Count > 0)
            await bulkCopy.WriteToServerAsync(scopeTable);

        return [hotScopeA, hotScopeB, unusedScope];
    }

    private static async Task UpdateStatisticsAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "UPDATE STATISTICS dbo.ClientScopes WITH FULLSCAN; UPDATE STATISTICS dbo.Clients WITH FULLSCAN;",
            connection)
        {
            CommandTimeout = 180
        };
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<MeasurementResult> MeasureLegacyQueryAsync(
        string connectionString,
        ServiceProvider configurationProvider,
        ScopeSet scopeSet)
    {
        return await MeasureAsync(
            connectionString,
            configurationProvider,
            async db =>
            {
                IReadOnlyList<string> names = scopeSet.ToValues();
                Dictionary<string, int> counts = await db.Clients
                    .SelectMany(c => c.AllowedScopes)
                    .Where(cs => names.Contains(cs.Scope))
                    .GroupBy(cs => cs.Scope)
                    .Select(g => new { Scope = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.Scope, x => x.Count);

                return new ScopeUsageCounts(names.Select(name =>
                    new KeyValuePair<ScopeName, int>(ScopeName.Create(name), counts.GetValueOrDefault(name, 0))));
            });
    }

    private static async Task<MeasurementResult> MeasureOptimizedServiceAsync(
        string connectionString,
        ServiceProvider configurationProvider,
        ScopeSet scopeSet)
    {
        return await MeasureAsync(
            connectionString,
            configurationProvider,
            db => new ScopeUsageService(db).GetClientReferenceCountsAsync(scopeSet));
    }

    private static async Task<MeasurementResult> MeasureAsync(
        string connectionString,
        ServiceProvider configurationProvider,
        Func<ConfigurationDbContext, Task<ScopeUsageCounts>> executeAsync)
    {
        var capture = new ListQuerySqlCaptureInterceptor();

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        DbContextOptions<ConfigurationDbContext> options =
            new DbContextOptionsBuilder<ConfigurationDbContext>()
                .UseApplicationServiceProvider(configurationProvider)
                .UseSqlServer(connection)
                .AddInterceptors(capture)
                .Options;

        await using var db = new ConfigurationDbContext(options);

        var stopwatch = Stopwatch.StartNew();
        ScopeUsageCounts counts = await executeAsync(db);
        stopwatch.Stop();

        (string sql, IReadOnlyList<(string Name, object? Value)> parameters) = Assert.Single(capture.Commands);
        long logicalReads = await SqlServerQueryDiagnostics.MeasureLogicalReadsAsync(
            connectionString, sql, parameters, "ClientScopes", "Clients");
        XDocument planDoc = await SqlServerQueryDiagnostics.CapturePlanAsync(connectionString, sql, parameters);

        bool touchesClientsTable = planDoc.Descendants(SqlServerQueryDiagnostics.ShowPlanNs + "Object").Any(obj =>
            string.Equals((string?)obj.Attribute("Table"), "[Clients]", StringComparison.OrdinalIgnoreCase));

        return new MeasurementResult(
            counts,
            logicalReads,
            stopwatch.Elapsed.TotalMilliseconds,
            planDoc.ToString(),
            planDoc.SeeksIndex(ScopeIndexName),
            touchesClientsTable);
    }

    private sealed record MeasurementResult(
        ScopeUsageCounts Counts,
        long TotalLogicalReads,
        double ElapsedMilliseconds,
        string ShowPlanXml,
        bool SeeksScopeIndex,
        bool TouchesClientsTable);
}

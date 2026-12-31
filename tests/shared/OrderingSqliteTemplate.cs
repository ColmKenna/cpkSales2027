using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Tests.Shared;

/// <summary>
///     Fills an empty SQLite database with the tables and the sample catalog. EF Core creates them once for the whole run,
///     and each test gets a copy, because creating them takes much longer than most tests do.
/// </summary>
internal static class OrderingSqliteTemplate
{
    private static readonly Lazy<Task<SqliteConnection>> Template = new(CreateAsync);
    private static readonly Lock Copying = new();

    public static async Task CopyToAsync(SqliteConnection target)
    {
        SqliteConnection template = await Template.Value;
        lock (Copying)
            template.BackupDatabase(target);
    }

    private static async Task<SqliteConnection> CreateAsync()
    {
        // It stays open for as long as the tests run, because the database is gone once it closes.
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new OrderingDbContext(
            new DbContextOptionsBuilder<OrderingDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        await SampleCatalog.SeedAsync(db);
        return connection;
    }
}

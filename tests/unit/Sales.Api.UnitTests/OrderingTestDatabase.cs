using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.UnitTests;

/// <summary>An in-memory SQLite database that holds the sample catalog and lasts until disposed.</summary>
internal sealed class OrderingTestDatabase : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    private OrderingTestDatabase()
    {
    }

    public static async Task<OrderingTestDatabase> CreateAsync()
    {
        var database = new OrderingTestDatabase();
        await database._connection.OpenAsync();
        await using OrderingDbContext db = database.CreateContext();
        await db.Database.EnsureCreatedAsync();
        await SampleCatalog.SeedAsync(db);
        return database;
    }

    public OrderingDbContext CreateContext(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<OrderingDbContext>().UseSqlite(_connection).AddInterceptors(interceptors).Options);

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}

/// <summary>Counts the commands that EF Core sends to read or save data.</summary>
internal sealed class CommandCounter : DbCommandInterceptor
{
    public int Count { get; private set; }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Count++;
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Count++;
        return ValueTask.FromResult(result);
    }
}

/// <summary>Captures the SQL text of read commands that EF Core sends.</summary>
internal sealed class SqlCaptureInterceptor : DbCommandInterceptor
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
}

/// <summary>Runs an action just before each save, to stand in for another request that saves first.</summary>
internal sealed class BeforeSaveInterceptor(Func<Task> action) : SaveChangesInterceptor
{
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        await action();
        return result;
    }
}

/// <summary>
///     Runs an action just before each transaction, to stand in for another request that saves first. SQLite allows one
///     transaction at a time, so the other request can't come later than that.
/// </summary>
internal sealed class BeforeTransactionInterceptor(Func<Task> action) : DbTransactionInterceptor
{
    public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
        DbConnection connection,
        TransactionStartingEventData eventData,
        InterceptionResult<DbTransaction> result,
        CancellationToken cancellationToken = default)
    {
        await action();
        return result;
    }
}

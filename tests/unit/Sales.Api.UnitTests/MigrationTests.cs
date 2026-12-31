using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.UnitTests;

public sealed class MigrationTests
{
    // Compares the model with the last migration's snapshot, which needs SQL Server's types but not a server.
    [Fact]
    public void Should_HaveAMigrationForEveryModelChange()
    {
        using var db = new OrderingDbContext(new DbContextOptionsBuilder<OrderingDbContext>().UseSqlServer().Options);
        Assert.False(db.Database.HasPendingModelChanges());
    }
}

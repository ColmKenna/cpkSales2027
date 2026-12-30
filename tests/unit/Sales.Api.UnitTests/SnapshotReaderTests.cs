using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Tablet;

namespace Sales.Api.UnitTests;

public sealed class SnapshotReaderTests
{
    [Fact]
    public async Task Should_ShareOneColdReadAcrossContextsAndKeepPricingLocalToTheOrder()
    {
        await using var database = await OrderingTestDatabase.CreateAsync();
        var gate = new PauseRead();
        await using OrderingDbContext first = database.CreateContext(gate);
        await using OrderingDbContext second = database.CreateContext();
        var product = new ProductFacts(Guid.NewGuid(), 10, UnitOfMeasure.Each, 1, 1, ProductAvailability.Active, null, []);
        var facts = new SnapshotFacts(0, 0, 0, [product], [new TierFacts(1, "Trade", 20, [])], [],
            [new PricedLocation(7, 1, [1]), new PricedLocation(8, 2, [])]);
        RepSnapshot row = await SaveAsync(second, facts.Pack());
        int unpacks = 0;
        using var reader = new SnapshotReader(65536, bytes =>
        {
            Interlocked.Increment(ref unpacks);
            return SnapshotFacts.Unpack(bytes);
        });
        var loading = reader.ReadAsync(first, row.Id, row.RepId, default);
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var waiting = reader.ReadAsync(second, row.Id, row.RepId, default);
        var other = reader.ReadAsync(second, row.Id, "other", default);
        gate.Release.SetResult();
        SnapshotEntry entry = Assert.IsType<SnapshotEntry>(await loading);
        Assert.Same(entry, await waiting);
        Assert.Null(await other);
        Assert.Null(await reader.ReadAsync(second, row.Id, "other", default));
        Assert.Equal(1, unpacks);
        var day = new DateOnly(2026, 7, 1);
        foreach (int id in new[] { 7, 8 })
        {
            SnapshotPrices prices = entry.Facts!.PricesAt(id, day)!;
            Assert.NotSame(prices, entry.Facts.PricesAt(id, day));
            Assert.Equal(facts.PricesAt(id, day)!.Find(product.Id)!.PriceAt(2), prices.Find(product.Id)!.PriceAt(2));
        }
        Assert.Null(entry.Facts!.PricesAt(99, day));
    }

    [Fact]
    public async Task Should_RetryUnknownIdsAndCacheLegacyMetadataOnlyForItsOwner()
    {
        await using var database = await OrderingTestDatabase.CreateAsync();
        await using OrderingDbContext db = database.CreateContext();
        using var reader = new SnapshotReader();
        var id = Guid.NewGuid();
        Assert.Null(await reader.ReadAsync(db, id, "rep", default));
        RepSnapshot row = await SaveAsync(db, null, id);
        Assert.Null(await reader.ReadAsync(db, id, "other", default));
        SnapshotEntry entry = Assert.IsType<SnapshotEntry>(await reader.ReadAsync(db, id, "rep", default));
        Assert.Same(entry, await reader.ReadAsync(db, id, "rep", default));
        Assert.Null(entry.Facts);
        Assert.Equal(row.TakenAtUtc, entry.TakenAtUtc);
        Assert.True(entry.ContainsLocation(7));
        Assert.False(entry.ContainsLocation(9));
        Assert.Null(await reader.ReadAsync(db, id, "other", default));
    }

    [Fact]
    public async Task Should_ReloadUnderCapacityPressure_When_OnlyOneEntryFits()
    {
        await using var database = await OrderingTestDatabase.CreateAsync();
        await using OrderingDbContext db = database.CreateContext();
        RepSnapshot row = await SaveAsync(db, null);
        var other = Guid.NewGuid();
        db.RepSnapshots.Add(new RepSnapshot
        {
            Id = other, RepId = row.RepId, TakenAtUtc = row.TakenAtUtc, LocationIds = row.LocationIds
        });
        await db.SaveChangesAsync();
        using var reader = new SnapshotReader(new SnapshotEntry(row, null).EstimateBytes(), SnapshotFacts.Unpack);
        var first = await reader.ReadAsync(db, row.Id, row.RepId, default);
        Assert.Same(first, await reader.ReadAsync(db, row.Id, row.RepId, default));
        var second = await reader.ReadAsync(db, other, row.RepId, default);
        Assert.NotNull(second);
        // The entry exceeding the size limit is returned to the caller but evicted from the cache.
        Assert.NotSame(second, await reader.ReadAsync(db, other, row.RepId, default));
    }

    [Fact]
    public async Task Should_ReturnAnOversizeSnapshotWithoutRetainingIt()
    {
        await using var database = await OrderingTestDatabase.CreateAsync();
        await using OrderingDbContext db = database.CreateContext();
        RepSnapshot row = await SaveAsync(db, null);
        using var reader = new SnapshotReader(1, SnapshotFacts.Unpack);
        SnapshotEntry? first = await reader.ReadAsync(db, row.Id, "rep", default);
        Assert.NotNull(first);
        Assert.NotSame(first, await reader.ReadAsync(db, row.Id, "rep", default));
    }

    private static async Task<RepSnapshot> SaveAsync(OrderingDbContext db, byte[]? prices, Guid? id = null)
    {
        var row = new RepSnapshot
        {
            Id = id ?? Guid.NewGuid(), RepId = "rep", TakenAtUtc = DateTimeOffset.UnixEpoch,
            LocationIds = [7, 8], Prices = prices
        };
        db.Reps.Add(new Rep { Id = "rep", Name = "Rep" });
        db.RepSnapshots.Add(row);
        await db.SaveChangesAsync();
        return row;
    }

    private sealed class PauseRead : DbCommandInterceptor
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Started.SetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return result;
        }
    }
}

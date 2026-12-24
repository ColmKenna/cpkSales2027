using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.UnitTests;

public sealed class ProductStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Added = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Changed = new(2026, 12, 24, 14, 30, 0, TimeSpan.Zero);

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ListEveryPriceNewestFirst_When_ThePriceChanges()
    {
        Guid product = await AddProductAsync(12m);

        ChangeBasePriceResult result = await StoreAt(Changed).ChangeBasePriceAsync(product, 12.50m, replacesPrice: 12m);

        Assert.Equal((ChangeBasePriceStatus.Changed, 12.50m), (result.Status, result.Item!.UnitPrice));
        ProductRecord saved = await ReadAsync(product);
        Assert.Equal(result.Item, saved.Item);
        Assert.Equal([new BasePriceEntry(12.50m, Changed), new BasePriceEntry(12m, Added)], saved.Prices);
    }

    [Fact]
    public async Task Should_KeepBothEntries_When_AnEarlierPriceReturns()
    {
        Guid product = await AddProductAsync(12m);
        ProductStore store = StoreAt(Changed);

        await store.ChangeBasePriceAsync(product, 12.50m, replacesPrice: 12m);
        await store.ChangeBasePriceAsync(product, 12m, replacesPrice: 12.50m);

        Assert.Equal([12m, 12.50m, 12m], (await ReadAsync(product)).Prices.Select(entry => entry.Price));
    }

    [Theory]
    [InlineData(12)]
    [InlineData(99)] // A repeated request still names the price that the first one replaced.
    public async Task Should_SucceedWithoutANewEntry_When_ThePriceIsAlreadyCurrent(int replacesPrice)
    {
        Guid product = await AddProductAsync(12m);

        ChangeBasePriceResult result = await StoreAt(Changed).ChangeBasePriceAsync(product, 12m, replacesPrice);

        Assert.Equal(ChangeBasePriceStatus.Changed, result.Status);
        Assert.Equal([new BasePriceEntry(12m, Added)], (await ReadAsync(product)).Prices);
    }

    [Fact]
    public async Task Should_ChangeNothing_When_TheCallerSawAnOlderPrice()
    {
        Guid product = await AddProductAsync(12m);
        ProductStore store = StoreAt(Changed);
        await store.ChangeBasePriceAsync(product, 12.50m, replacesPrice: 12m);

        ChangeBasePriceResult stale = await store.ChangeBasePriceAsync(product, 11m, replacesPrice: 12m);

        Assert.Equal(new ChangeBasePriceResult(ChangeBasePriceStatus.CurrentPriceChanged), stale);
        await AssertPricesAsync(product, 12.50m, 12m);
    }

    [Fact]
    public async Task Should_ChangeNothing_When_AnotherRequestSavesFirst()
    {
        Guid product = await AddProductAsync(12m);
        await using OrderingDbContext db = _database.CreateContext(new BeforeSaveInterceptor(
            () => StoreAt(Changed).ChangeBasePriceAsync(product, 12.50m, replacesPrice: 12m)));

        ChangeBasePriceResult late = await new ProductStore(db, TimeProvider.System)
            .ChangeBasePriceAsync(product, 11m, replacesPrice: 12m);

        Assert.Equal(ChangeBasePriceStatus.CurrentPriceChanged, late.Status);
        Assert.False(db.ChangeTracker.HasChanges());
        await AssertPricesAsync(product, 12.50m, 12m);
    }

    [Fact]
    public async Task Should_ReportNotFound_When_ProductIsUnknown()
    {
        ProductStore store = StoreAt(Changed);

        Assert.Null(await store.FindAsync(Guid.NewGuid()));
        Assert.Equal(
            ChangeBasePriceStatus.NotFound, (await store.ChangeBasePriceAsync(Guid.NewGuid(), 1m, 1m)).Status);
    }

    private ProductStore StoreAt(DateTimeOffset now) => new(_db, new FixedTimeProvider(now));

    private async Task<Guid> AddProductAsync(decimal price) =>
        (await new CatalogStore(_db, new FixedTimeProvider(Added)).TryAddAsync("SUN-200", "SPF30", price)).Item!.Id;

    private async Task<ProductRecord> ReadAsync(Guid product)
    {
        await using OrderingDbContext db = _database.CreateContext();
        return (await new ProductStore(db, TimeProvider.System).FindAsync(product))!;
    }

    /// <summary>Checks the whole history, newest first, and that its first entry is the current price.</summary>
    private async Task AssertPricesAsync(Guid product, params decimal[] expected)
    {
        ProductRecord saved = await ReadAsync(product);
        Assert.Equal(expected, saved.Prices.Select(entry => entry.Price));
        Assert.Equal(expected[0], saved.Item.UnitPrice);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

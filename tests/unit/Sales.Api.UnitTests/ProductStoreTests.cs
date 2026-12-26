using System.Globalization;
using Microsoft.Extensions.Time.Testing;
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
        Assert.Equal([new BasePriceEntry(12.50m, UnitOfMeasure.Each, Changed), new BasePriceEntry(12m, UnitOfMeasure.Each, Added)], saved.Prices);
    }

    [Fact]
    public async Task Should_KeepBothEntries_When_AnEarlierPriceReturns()
    {
        Guid product = await AddProductAsync(12m);

        await StoreAt(Changed).ChangeBasePriceAsync(product, 12.50m, replacesPrice: 12m);
        await StoreAt(Changed.AddMinutes(1)).ChangeBasePriceAsync(product, 12m, replacesPrice: 12.50m);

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
        Assert.Equal([new BasePriceEntry(12m, UnitOfMeasure.Each, Added)], (await ReadAsync(product)).Prices);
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

    [Theory]
    [InlineData("2027-01-05", "2027-01-05T00:00:00Z")]
    [InlineData("2027-07-01", "2027-06-30T23:00:00Z")] // Summer time: the day begins an hour earlier in UTC.
    public async Task Should_SwitchWhenTheDayBeginsInIreland_When_APriceIsScheduled(string day, string start)
    {
        Guid product = await AddProductAsync(12m);
        DateOnly startsOn = DateOnly.Parse(day, CultureInfo.InvariantCulture);
        DateTimeOffset startsAt = DateTimeOffset.Parse(start, CultureInfo.InvariantCulture);

        Assert.Equal(
            SchedulePriceStatus.Scheduled, await StoreAt(Changed).SchedulePriceAsync(product, 13m, startsOn));

        Assert.Equal(0, await StoreAt(startsAt.AddTicks(-1)).StartDuePricesAsync());
        ProductRecord before = await ReadAsync(product);
        Assert.Equal((12m, new ScheduledPrice(13m, startsOn)), (before.Item.UnitPrice, Assert.Single(before.ScheduledPrices)));
        Assert.Equal([new BasePriceEntry(12m, UnitOfMeasure.Each, Added)], before.Prices);

        Assert.Equal(1, await StoreAt(startsAt).StartDuePricesAsync());
        Assert.Equal(0, await StoreAt(startsAt).StartDuePricesAsync());
        ProductRecord after = await ReadAsync(product);
        Assert.Equal((13m, 0), (after.Item.UnitPrice, after.ScheduledPrices.Count));
        Assert.Equal([new BasePriceEntry(13m, UnitOfMeasure.Each, startsAt), new BasePriceEntry(12m, UnitOfMeasure.Each, Added)], after.Prices);
        Assert.Equal(startsOn, DateOnly.FromDateTime(after.Prices[0].EffectiveFromUtc!.Value.DateTime));
    }

    [Fact]
    public async Task Should_EndOnTheLastPrice_When_SeveralBecameDueWhileNothingRan()
    {
        Guid product = await AddProductAsync(12m);
        Guid other = await AddProductAsync(5m, "OTHER");
        ProductStore store = StoreAt(Changed);
        await store.SchedulePriceAsync(product, 14m, new DateOnly(2027, 2, 1));
        await store.SchedulePriceAsync(product, 13m, new DateOnly(2027, 1, 1));
        await store.SchedulePriceAsync(product, 15m, new DateOnly(2027, 3, 1));
        await store.SchedulePriceAsync(other, 6m, new DateOnly(2027, 1, 1));
        Assert.Equal([13m, 14m, 15m], (await ReadAsync(product)).ScheduledPrices.Select(price => price.Price));

        Assert.Equal(3, await StoreAt(new DateTimeOffset(2027, 2, 10, 0, 0, 0, TimeSpan.Zero)).StartDuePricesAsync());

        await AssertPricesAsync(product, 14m, 13m, 12m);
        await AssertPricesAsync(other, 6m, 5m);
        Assert.Equal(15m, Assert.Single((await ReadAsync(product)).ScheduledPrices).Price);
    }

    [Fact]
    public async Task Should_ChangeNothing_When_APriceAlreadyStartsThatDayOrTheDayIsNotLater()
    {
        Guid product = await AddProductAsync(12m);
        ProductStore store = StoreAt(Changed);
        var day = new DateOnly(2027, 1, 1);
        await store.SchedulePriceAsync(product, 13m, day);

        Assert.Equal(SchedulePriceStatus.DuplicateDate, await store.SchedulePriceAsync(product, 14m, day));
        Assert.Equal(
            SchedulePriceStatus.NotInFuture, await store.SchedulePriceAsync(product, 14m, new DateOnly(2026, 12, 24)));
        Assert.Equal(SchedulePriceStatus.NotFound, await store.SchedulePriceAsync(Guid.NewGuid(), 14m, day));

        Assert.Equal([new ScheduledPrice(13m, day)], (await ReadAsync(product)).ScheduledPrices);
        await AssertPricesAsync(product, 12m);
    }

    [Fact]
    public async Task Should_KeepTheSchedule_When_ThePriceChangesNow()
    {
        Guid product = await AddProductAsync(12m);
        await StoreAt(Added).SchedulePriceAsync(product, 13m, new DateOnly(2027, 1, 1));

        await StoreAt(Changed).ChangeBasePriceAsync(product, 12.50m, replacesPrice: 12m);

        await AssertPricesAsync(product, 12.50m, 12m);
        await StoreAt(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)).StartDuePricesAsync();
        await AssertPricesAsync(product, 13m, 12.50m, 12m);
    }

    [Fact]
    public async Task Should_StartADuePriceFirst_When_ThePriceIsChangedBeforeTheServiceRan()
    {
        Guid product = await AddProductAsync(12m);
        await StoreAt(Added).SchedulePriceAsync(product, 13m, new DateOnly(2026, 12, 24));
        ProductStore store = StoreAt(Changed);

        // The caller saw 12 because the scheduled price was late, so they must decide again with 13 in view.
        Assert.Equal(
            ChangeBasePriceStatus.CurrentPriceChanged,
            (await store.ChangeBasePriceAsync(product, 12.50m, replacesPrice: 12m)).Status);
        await store.ChangeBasePriceAsync(product, 12.50m, replacesPrice: 13m);
        Assert.Equal(0, await store.StartDuePricesAsync());

        await AssertPricesAsync(product, 12.50m, 13m, 12m);
    }

    [Fact]
    public async Task Should_RemoveOnlyAPriceThatHasNotStarted_When_Cancelled()
    {
        Guid product = await AddProductAsync(12m);
        var (first, second) = (new DateOnly(2027, 1, 1), new DateOnly(2027, 2, 1));
        ProductStore store = StoreAt(Changed);
        await store.SchedulePriceAsync(product, 13m, first);
        await store.SchedulePriceAsync(product, 14m, second);

        ProductStore later = StoreAt(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.False(await later.CancelScheduledPriceAsync(product, first)); // Due, although not started yet.
        await later.StartDuePricesAsync();
        Assert.False(await later.CancelScheduledPriceAsync(product, first));
        Assert.True(await later.CancelScheduledPriceAsync(product, second));
        Assert.False(await later.CancelScheduledPriceAsync(product, second));

        Assert.Empty((await ReadAsync(product)).ScheduledPrices);
        await AssertPricesAsync(product, 13m, 12m);
        Assert.Equal(SchedulePriceStatus.Scheduled, await later.SchedulePriceAsync(product, 15m, second));
    }

    [Fact]
    public async Task Should_KeepThePriceAndRecordTheNewUnit_When_TheMeasureChanges()
    {
        Guid product = await AddProductAsync(12m);
        ProductStore store = StoreAt(Changed);
        var kilograms = new ProductMeasure(UnitOfMeasure.Kilogram, 1m, 0.5m);

        CatalogItemSummary saved = (await store.SetMeasureAsync(product, kilograms)).Item!;

        Assert.Equal((12m, kilograms), (saved.UnitPrice, saved.Measure));
        ProductRecord read = await ReadAsync(product);
        Assert.Equal(saved, read.Item);
        Assert.Equal(
            [(12m, UnitOfMeasure.Kilogram, Changed), (12m, UnitOfMeasure.Each, Added)],
            read.Prices.Select(entry => (entry.Price, entry.Unit, entry.EffectiveFromUtc!.Value)));

        // Another minimum or step is no new price.
        var tenths = new ProductMeasure(UnitOfMeasure.Kilogram, 0.2m, 0.1m);
        Assert.Equal(tenths, (await store.SetMeasureAsync(product, tenths)).Item!.Measure);
        Assert.Equal(2, (await ReadAsync(product)).Prices.Count);
        Assert.Equal(SetMeasureStatus.NotFound, (await store.SetMeasureAsync(Guid.NewGuid(), tenths)).Status);
    }

    [Fact]
    public async Task Should_StartAScheduledPriceInTheUnitOfThatDay_When_TheMeasureChangedBefore()
    {
        Guid product = await AddProductAsync(12m);
        ProductStore store = StoreAt(Changed);
        await store.SchedulePriceAsync(product, 13m, new DateOnly(2027, 1, 1));
        await store.SchedulePriceAsync(product, 14m, new DateOnly(2027, 2, 1));
        await store.SetMeasureAsync(product, new ProductMeasure(UnitOfMeasure.Kilogram, 1m, 0.5m));

        // The second price is due when the unit changes again, so it started in the old unit.
        ProductStore later = StoreAt(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await later.StartDuePricesAsync();
        ProductStore last = StoreAt(new DateTimeOffset(2027, 2, 1, 9, 0, 0, TimeSpan.Zero));
        await last.SetMeasureAsync(product, new ProductMeasure(UnitOfMeasure.Litre, 1m, 1m));

        Assert.Equal(
            [
                (14m, UnitOfMeasure.Litre), (14m, UnitOfMeasure.Kilogram), (13m, UnitOfMeasure.Kilogram),
                (12m, UnitOfMeasure.Kilogram), (12m, UnitOfMeasure.Each)
            ],
            (await ReadAsync(product)).Prices.Select(entry => (entry.Price, entry.Unit)));
    }

    [Fact]
    public async Task Should_SaveAndClearWatchedFlagAndNote_When_Toggled()
    {
        Guid product = await AddProductAsync(12m);
        ProductStore store = StoreAt(Changed);

        ProductRecord initial = await ReadAsync(product);
        Assert.False(initial.IsWatched);
        Assert.Null(initial.WatchedNote);

        Assert.True(await store.SetWatchedAsync(product, isWatched: true, "  Controlled batch  "));
        ProductRecord watched = await ReadAsync(product);
        Assert.True(watched.IsWatched);
        Assert.Equal("Controlled batch", watched.WatchedNote);

        Assert.True(await store.SetWatchedAsync(product, isWatched: true, "   "));
        ProductRecord withoutNote = await ReadAsync(product);
        Assert.True(withoutNote.IsWatched);
        Assert.Null(withoutNote.WatchedNote);

        Assert.True(await store.SetWatchedAsync(product, isWatched: true, "Recheck lot 42"));
        Assert.True(await store.SetWatchedAsync(product, isWatched: false, "Ignored when unwatching"));
        ProductRecord unmarked = await ReadAsync(product);
        Assert.False(unmarked.IsWatched);
        Assert.Null(unmarked.WatchedNote);

        Assert.False(await store.SetWatchedAsync(Guid.NewGuid(), isWatched: true, "Missing"));
    }

    private ProductStore StoreAt(DateTimeOffset now) => new(_db, new FakeTimeProvider(now));

    private async Task<Guid> AddProductAsync(decimal price, string code = "SUN-200") =>
        (await new CatalogStore(_db, new FakeTimeProvider(Added)).TryAddAsync(code, "SPF30", price)).Item!.Id;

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
}

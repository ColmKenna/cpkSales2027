using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class QuantityBreakStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private static readonly PriceNotAbove AtBase = new(2.40m);

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private PriceTierStore _tiers = null!;
    private QuantityBreakStore _store = null!;
    private RepProductStore _products = null!;
    private DraftOrderStore _orders = null!;
    private int _customer;
    private int _shop;
    private Guid _spf30;
    private Guid _balm;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _tiers = new PriceTierStore(_db);
        _store = new QuantityBreakStore(_db);
        _products = new RepProductStore(_db, TimeProvider.System);

        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        _customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(_customer, "Shop", town)).Location!.Id;
        var coverage = new CoverageStore(_db, geography, new RepStore(_db), TimeProvider.System);
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, _shop), new StaffMember(Colm, "Colm", null), "manager",
            [new ExpectedMove(null, 1)]));
        _orders = new DraftOrderStore(_db, coverage, _products, TestCutOff.FarAway(), TimeProvider.System);

        var catalog = new CatalogStore(_db, TimeProvider.System);
        _spf30 = (await catalog.TryAddAsync("SUN-200", "SPF30", 2.40m)).Item!.Id;
        _balm = (await catalog.TryAddAsync("SUN-300", "Balm", 10m)).Item!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Theory]
    [InlineData(1, 240)]
    [InlineData(9, 240)]
    [InlineData(10, 200)]
    [InlineData(29, 200)]
    [InlineData(30, 175)]
    [InlineData(99_999, 175)]
    public async Task Should_UseTheLowestPriceThatTheQuantityReaches_When_AProductHasBreaks(int quantity, int cents)
    {
        await AddAsync(30, 1.75m);
        await AddAsync(10, 2m);
        await AddAsync(40, 1.90m);

        decimal price = cents / 100m;
        Assert.Equal(price, (await ReadProductAsync()).PriceAt(quantity));
        int order = (await StartAsync(_spf30, quantity)).OrderId!.Value;
        Assert.Equal(price, Assert.Single((await ReadAsync(order)).Lines).UnitPrice);
    }

    [Fact]
    public async Task Should_NeverCombineATierWithABreak_When_ACustomerHasBoth()
    {
        await AddAsync(10, 2m);
        await AddAsync(30, 1.75m);
        await AssignTierAsync("Tier A", 20m);

        // 20% off gives 1.92, which beats the first break and not the second.
        RepProduct product = await ReadProductAsync();
        Assert.Equal((1.92m, 2.40m), (product.UnitPrice, product.BasePrice));
        Assert.Equal([new PriceStep(30, 1.75m)], product.Breaks);

        // What does not win is kept as well, so that the rep can explain the price.
        Assert.Equal(2.40m, product.BasePrice);
        Assert.Equal([new TierCandidate("Tier A", 1.92m)], product.TierPrices);
        Assert.Equal([new PriceStep(10, 2m), new PriceStep(30, 1.75m)], product.AllBreaks);
        Assert.Equal([1.92m, 1.75m], new[] { product.PriceAt(10), product.PriceAt(30) });

        // Without a location there is no customer, so only the base price is compared.
        RepProduct atBase = Assert.Single(await _products.ReadAsync(Colm, [_spf30]));
        Assert.Equal(2m, atBase.PriceAt(10));
        Assert.Empty(atBase.TierPrices);
    }

    [Fact]
    public async Task Should_SayWhichPriceIsNotHigher_When_ABreakMayNeverApply()
    {
        await AddAsync(10, 2m);
        Assert.Null((await AddAsync(20, 1.90m)).NotAbove);
        Assert.Equal(AtBase, (await AddAsync(5, 2.40m)).NotAbove);
        Assert.Equal(new PriceNotAbove(1.90m, FromQuantity: 20), (await AddAsync(30, 1.95m)).NotAbove);
        Assert.Equal(new PriceNotAbove(1.90m, FromQuantity: 20), (await AddAsync(31, 1.90m)).NotAbove);

        // No customer needs to have a tier for it to count. One that asks the base price says nothing.
        await _tiers.AddAsync("List", null);
        await _tiers.AddAsync("Tier A", 20m);
        await _tiers.AddAsync("Tier B", 25m);
        Assert.Equal(
            [
                AtBase,
                new PriceNotAbove(1.80m, TierName: "Tier B", OtherTiers: 1),
                new PriceNotAbove(1.80m, TierName: "Tier B"),
                new PriceNotAbove(1.90m, FromQuantity: 20),
                new PriceNotAbove(1.90m, FromQuantity: 20)
            ],
            (await _store.ListAsync(_spf30)).Select(entry => entry.NotAbove));
    }

    [Fact]
    public async Task Should_IgnoreABreak_When_TheProductIsSoldByAnotherUnit()
    {
        await AddAsync(10, 2m);
        await SellAsync(UnitOfMeasure.Kilogram, 1m, 0.5m);

        Assert.Empty((await ReadProductAsync()).Breaks);
        Assert.Equal(AddQuantityBreakStatus.UnitChanged, (await _store.AddAsync(_spf30, 20, 1m, UnitOfMeasure.Each)).Status);
        Assert.Equal(
            AddQuantityBreakStatus.NotAboveMinimum, (await _store.AddAsync(_spf30, 1m, 1m, UnitOfMeasure.Kilogram)).Status);
        Assert.Equal(
            AddQuantityBreakStatus.Added, (await _store.AddAsync(_spf30, 2.25m, 2.10m, UnitOfMeasure.Kilogram)).Status);
        Assert.Equal([(2.25m, true), (10m, false)],
            (await _store.ListAsync(_spf30)).Select(entry => (entry.FromQuantity, entry.IsInUse)));
        RepProduct product = await ReadProductAsync();
        Assert.Equal([2.40m, 2.10m], new[] { product.PriceAt(2m), product.PriceAt(2.5m) });

        await SellAsync(UnitOfMeasure.Each, 1m, 1m);
        Assert.Equal([new PriceStep(10, 2m)], (await ReadProductAsync()).Breaks);
    }

    [Fact]
    public async Task Should_FixThePriceForTheQuantity_When_AnOrderIsSubmitted()
    {
        await AddAsync(10, 2m);
        int order = (await StartAsync(_spf30, 8)).OrderId!.Value;
        Assert.Equal(DraftOrderStatus.Done, (await SetAsync(_spf30, 12, LocationOrderState.Draft)).Status);
        Assert.Equal(DraftOrderStatus.Changed, (await SubmitAsync(2.40m)).Status);
        Assert.Equal(DraftOrderStatus.Done, (await SubmitAsync(2m)).Status);
        Assert.Equal(DraftOrderStatus.Done, (await SubmitAsync(2m)).Status);

        // Neither a new quantity nor a change to the breaks touches the price that is fixed.
        Assert.Equal(DraftOrderStatus.Done, (await SetAsync(_spf30, 3, LocationOrderState.Pending)).Status);
        Assert.True(await _store.RemoveAsync(_spf30, 10, UnitOfMeasure.Each));
        Assert.Equal(2m, Assert.Single((await ReadAsync(order)).Lines).UnitPrice);

        // A new product gets the price for its quantity, if that is what the rep saw.
        await AddAsync(6, 9m, _balm);
        Assert.Equal(DraftOrderStatus.Changed, (await SetAsync(_balm, 6, LocationOrderState.Pending, 10m)).Status);
        Assert.Equal(DraftOrderStatus.Done, (await SetAsync(_balm, 6, LocationOrderState.Pending, 9m)).Status);
        Assert.Equal([9m, 2m], (await ReadAsync(order)).Lines.Select(line => line.UnitPrice!.Value));

        Task<DraftOrderResult> SubmitAsync(decimal price) =>
            _orders.SubmitAsync(_shop, Colm, order, [new ReviewedLine(_spf30, 12, price)]);

        Task<DraftOrderResult> SetAsync(Guid product, decimal quantity, LocationOrderState state, decimal? seen = null) =>
            _orders.SetLineAsync(
                new SetLineRequest(_shop, Colm, order, new OrderEntry(product, quantity, UnitOfMeasure.Each), state, seen));
    }

    [Fact]
    public async Task Should_ChangeNothing_When_ABreakCannotBeAddedOrRemoved()
    {
        await AddAsync(10, 2m);

        Assert.Equal(AddQuantityBreakStatus.DuplicateQuantity, (await _store.AddAsync(_spf30, 10, 1m, UnitOfMeasure.Each)).Status);
        Assert.Equal(AddQuantityBreakStatus.NotAboveMinimum, (await _store.AddAsync(_spf30, 1, 1m, UnitOfMeasure.Each)).Status);
        Assert.Equal(
            AddQuantityBreakStatus.ProductNotFound, (await _store.AddAsync(Guid.NewGuid(), 10, 1m, UnitOfMeasure.Each)).Status);
        Assert.False(await _store.RemoveAsync(_spf30, 11, UnitOfMeasure.Each));
        Assert.False(await _store.RemoveAsync(_spf30, 10, UnitOfMeasure.Kilogram));
        Assert.False(await _store.RemoveAsync(_balm, 10, UnitOfMeasure.Each));
        Assert.Equal([new QuantityBreakEntry(10, 2m, UnitOfMeasure.Each, true, null)], await _store.ListAsync(_spf30));
    }

    private async Task<QuantityBreakEntry> AddAsync(decimal from, decimal price, Guid? product = null)
    {
        AddQuantityBreakResult result = await _store.AddAsync(product ?? _spf30, from, price, UnitOfMeasure.Each);
        Assert.Equal(AddQuantityBreakStatus.Added, result.Status);
        return result.Break!;
    }

    private async Task AssignTierAsync(string name, decimal percentOff)
    {
        int tier = (await _tiers.AddAsync(name, percentOff))!.Id;
        Assert.Equal(
            SetCustomerPriceTiersStatus.Saved, await new CustomerPriceTierStore(_db, _tiers).SetAsync(_customer, [tier], []));
    }

    private async Task SellAsync(UnitOfMeasure unit, decimal minimum, decimal step) => Assert.Equal(
        SetMeasureStatus.Set,
        (await new ProductStore(_db, TimeProvider.System).SetMeasureAsync(
            _spf30, new ProductMeasure(unit, minimum, step))).Status);

    private async Task<RepProduct> ReadProductAsync() =>
        Assert.Single(await _products.ReadAtAsync(_shop, Colm, [_spf30]));

    private Task<DraftOrderResult> StartAsync(Guid product, decimal quantity) => _orders.StartAsync(
        _shop, Colm, Guid.NewGuid(), new OrderEntry(product, quantity, UnitOfMeasure.Each));

    private async Task<DraftOrder> ReadAsync(int order) => (await _orders.ReadAsync(_shop, Colm, order)).Order!;
}

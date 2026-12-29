using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;
using Sales.Web.Services;

namespace Sales.Api.UnitTests;

public sealed class PriceOverrideTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private DraftOrderStore _store = null!;
    private int _shop;
    private Guid _spf30;
    private Guid _balm;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(customer, "Murphy's Pharmacy", town)).Location!.Id;
        var coverage = new CoverageStore(_db, geography, new RepStore(_db), TimeProvider.System);
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, _shop), new StaffMember(Colm, "Colm", null), "manager",
            [new ExpectedMove(null, 1)]));
        var catalog = new CatalogStore(_db, TimeProvider.System);
        _spf30 = (await catalog.TryAddAsync("SPF-30", "SPF30", 10m)).Item!.Id;
        _balm = (await catalog.TryAddAsync("BAL-1", "Balm", 4m)).Item!.Id;
        _store = new DraftOrderStore(
            _db, coverage, new RepProductStore(_db, TimeProvider.System), TestCutOff.FarAway(), TimeProvider.System);
        await AllowAsync(10m);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Theory]
    [InlineData("10", "10", "9")]
    [InlineData("1.99", "10", "1.80")]
    [InlineData("10", "0", "10")]
    [InlineData("10", "12.5", "8.75")]
    [InlineData("0.01", "99.99", "0.01")]
    [InlineData("1000000", "99.99", "100")]
    public void Should_RoundTheFloorUp_When_ThePercentLeavesPartOfACent(string price, string percent, string floor) =>
        Assert.Equal(Number(floor), DiscountAllowance.FloorFor(Number(price), Number(percent)));

    [Fact]
    public async Task Should_ApplyALowerPrice_When_ItIsWithinTheAllowance()
    {
        int order = await StartAsync(6);

        DraftOrderLine before = await ReadLineAsync(order);
        Assert.Equal((10m, 10m, 9m, null), (before.UnitPrice, before.ResolvedPrice, before.FloorPrice, before.Override));
        Assert.Equal(DraftOrderStatus.PriceNotLower, await OverrideAsync(order, 10.50m));
        Assert.Equal(DraftOrderStatus.PriceNotLower, await OverrideAsync(order, 10m));
        Assert.Equal(DraftOrderStatus.BelowFloor, await OverrideAsync(order, 8.50m));
        Assert.Null((await ReadLineAsync(order)).Override);
        Assert.Equal(DraftOrderStatus.Done, await OverrideAsync(order, 9m));
        Assert.Equal(DraftOrderStatus.Done, await OverrideAsync(order, 9.25m));

        DraftOrderLine line = await ReadLineAsync(order);
        Assert.Equal((9.25m, 10m, 9m, false), (line.UnitPrice, line.ResolvedPrice, line.FloorPrice, line.NeedsNewPrice));
        Assert.Equal(new PriceOverride(9.25m, "Match local competitor"), line.Override);

        for (int i = 0; i < 2; i++)
            Assert.Equal(DraftOrderStatus.Done, await RemoveAsync(order));
        Assert.Equal((10m, null), ((await ReadLineAsync(order)).UnitPrice, (await ReadLineAsync(order)).Override));
    }

    [Fact]
    public async Task Should_RefuseAnyLowerPrice_When_TheRepHasNoAllowance()
    {
        await AllowAsync(0m);
        int order = await StartAsync(6);

        Assert.Equal(DraftOrderStatus.BelowFloor, await OverrideAsync(order, 9.99m));
        Assert.Equal(DraftOrderStatus.Changed, (await _store.OverridePriceAsync(
            new PriceOverrideRequest(_shop, Colm, order, _balm, 3m, "Not on the order"))).Status);
        Assert.Equal(DraftOrderStatus.NotFound, (await _store.OverridePriceAsync(
            new PriceOverrideRequest(_shop, "rep-aoife", order, _spf30, 9.99m, "Another rep's"))).Status);
    }

    [Fact]
    public async Task Should_FixBothPrices_When_AnOverriddenDraftIsSubmitted()
    {
        int order = await StartAsync(6);
        await OverrideAsync(order, 9.25m);
        Assert.Equal(DraftOrderStatus.Changed, await SubmitAsync(order, 6, 10m));
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, 6, 9.25m));
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, 6, 9.25m));
        await SetPriceAsync(20m);

        LocationOrderLine stored = await ReadStoredAsync(order);
        Assert.Equal((9.25m, 9.25m, 10m), (stored.UnitPrice, stored.OverridePrice, stored.PriceBeforeOverride));

        // It stays open to change, from the fixed price and not from today's.
        const LocationOrderState pending = LocationOrderState.Pending;
        Assert.Equal(DraftOrderStatus.Closed, await OverrideAsync(order, 9.50m));
        Assert.Equal(DraftOrderStatus.PriceNotLower, await OverrideAsync(order, 10m, pending));
        Assert.Equal(DraftOrderStatus.Done, await OverrideAsync(order, 9.50m, pending));
        Assert.Equal((9.50m, 10m), ((await ReadStoredAsync(order)).UnitPrice, (await ReadStoredAsync(order)).PriceBeforeOverride));
        Assert.Equal(DraftOrderStatus.Done, (await _store.SetLineAsync(
            new SetLineRequest(_shop, Colm, order, new OrderEntry(_spf30, 8m), pending))).Status);
        Assert.Equal((9.50m, 8m), ((await ReadStoredAsync(order)).UnitPrice, (await ReadStoredAsync(order)).Quantity));

        // A smaller allowance leaves what is agreed already.
        await AllowAsync(1m);
        DraftOrderLine line = await ReadLineAsync(order);
        Assert.Equal((9.50m, 9.90m, false), (line.UnitPrice, line.FloorPrice, line.NeedsNewPrice));
        Assert.Equal(DraftOrderStatus.BelowFloor, await OverrideAsync(order, 9.60m, pending));

        for (int i = 0; i < 2; i++)
            Assert.Equal(DraftOrderStatus.Done, await RemoveAsync(order, pending));
        stored = await ReadStoredAsync(order);
        Assert.Equal((10m, null, null, null),
            (stored.UnitPrice, stored.OverridePrice, stored.OverrideReason, stored.PriceBeforeOverride));

        await SetStateAsync(order, LocationOrderState.Accepted);
        Assert.Equal(DraftOrderStatus.Closed, await OverrideAsync(order, 9.50m, pending));
        Assert.Equal(DraftOrderStatus.Closed, await RemoveAsync(order, pending));
    }

    [Fact]
    public async Task Should_LowerTheFixedPrice_When_ASubmittedLineHadNoOverride()
    {
        int order = await StartAsync(6);
        await SubmitAsync(order, 6, 10m);

        Assert.Equal(DraftOrderStatus.Done, await OverrideAsync(order, 9m, LocationOrderState.Pending));

        LocationOrderLine stored = await ReadStoredAsync(order);
        Assert.Equal((9m, 10m), (stored.UnitPrice, stored.PriceBeforeOverride));
    }

    [Fact]
    public async Task Should_NotSubmit_When_TheOverrideIsBelowTheFloorByThen()
    {
        int order = await StartAsync(6);
        await OverrideAsync(order, 9.25m);

        await SetPriceAsync(12m);

        DraftOrderLine line = await ReadLineAsync(order);
        Assert.Equal((9.25m, 10.80m, true), (line.UnitPrice, line.FloorPrice, line.NeedsNewPrice));
        Assert.Equal(DraftOrderStatus.Changed, await SubmitAsync(order, 6, 9.25m));
        Assert.Equal(DraftOrderStatus.Changed, await SubmitAsync(order, 6, 12m));
        await OverrideAsync(order, 11m);
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, 6, 11m));
    }

    [Fact]
    public async Task Should_GiveTheBetterPrice_When_AQuantityBreakBeatsTheOverride()
    {
        await new QuantityBreakStore(_db).AddAsync(_spf30, 10m, 8m, UnitOfMeasure.Each);
        int order = await StartAsync(6);
        await OverrideAsync(order, 9.25m);

        await SetQuantityAsync(order, 10m, UnitOfMeasure.Each);
        DraftOrderLine line = await ReadLineAsync(order);
        Assert.Equal((8m, 8m, 7.20m, false), (line.UnitPrice, line.ResolvedPrice, line.FloorPrice, line.NeedsNewPrice));

        // The break is not reached any more, so the override counts again.
        await SetQuantityAsync(order, 6m, UnitOfMeasure.Each);
        Assert.Equal(9.25m, (await ReadLineAsync(order)).UnitPrice);

        await SetQuantityAsync(order, 10m, UnitOfMeasure.Each);
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, 10m, 8m));
        LocationOrderLine stored = await ReadStoredAsync(order);
        Assert.Equal((8m, null, null), (stored.UnitPrice, stored.OverridePrice, stored.OverrideReason));
    }

    [Fact]
    public async Task Should_DropTheOverride_When_TheProductIsSoldInAnotherUnit()
    {
        int order = await StartAsync(6);
        await OverrideAsync(order, 9.25m);
        await _db.CatalogItems.Where(item => item.Id == _spf30)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, UnitOfMeasure.Kilogram));

        Assert.Equal(DraftOrderStatus.Changed, await OverrideAsync(order, 9.50m));
        await SetQuantityAsync(order, 5m, UnitOfMeasure.Kilogram);

        DraftOrderLine line = await ReadLineAsync(order);
        Assert.Equal((10m, null), (line.UnitPrice, line.Override));
    }

    [Fact]
    public async Task Should_KeepTheAllowance_When_TheRepsNameChanges()
    {
        var store = new RepAllowanceStore(_db, new RepStore(_db));
        Assert.Equal(new Allowances(10m, 0), (await store.ListAsync())[Colm]);

        await new RepStore(_db).SaveAsync(new StaffMember(Colm, "Colm K", null));
        await store.SetAsync(new StaffMember("rep-new", "New", null), new Allowances(7.5m, 12));

        IReadOnlyDictionary<string, Allowances> allowances = await store.ListAsync();
        Assert.Equal((new(10m, 0), new(7.5m, 12)), (allowances[Colm], allowances["rep-new"]));
        await store.SetAsync(new StaffMember("rep-new", "New", null), new Allowances(0m, 12));
        Assert.Equal(new Allowances(0m, 12), (await store.ListAsync())["rep-new"]);
        await store.SetAsync(new StaffMember("rep-new", "New", null), default);
        Assert.DoesNotContain("rep-new", (await store.ListAsync()).Keys);
    }

    [Fact]
    public void Should_CompareTheOverrideWithTheNextPrice_When_ExplainingTheLine()
    {
        var product = new RepProductDto(Guid.NewGuid(), "SPF30", "SPF30", 10m, new MeasureDto("Each", 1m, 1m), "Active")
        {
            BasePrice = 10m, Breaks = [new(10m, 9.5m), new(20m, 9m)], AllBreaks = [new(10m, 9.5m), new(20m, 9m)]
        };

        PriceBreakdown lower = PriceBreakdown.For(product, 6m, 9.25m);
        Assert.Equal($"your Price Override (better than the base price {10m:C})", lower.SourceText);
        Assert.Equal($"quantity break 20+ (better than your Price Override {9.25m:C})", PriceBreakdown.For(product, 20m, 9.25m).SourceText);
        Assert.Equal("base price", PriceBreakdown.For(product, 6m, 10m).Winner.Name);

        // Only the break that beats the override is worth more pieces, and the saving counts from the override.
        RepProductDto overridden = product.WithOverride(9.25m);
        Assert.Null(BreakPrompt.Find(overridden, 8m));
        Assert.Equal(5m, BreakPrompt.Find(overridden, 15m)!.Saving);
        Assert.Equal(product, product.WithOverride(10m));
    }

    private static decimal Number(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    private Task AllowAsync(decimal percent) =>
        new RepAllowanceStore(_db, new RepStore(_db)).SetAsync(
            new StaffMember(Colm, "Colm", null), new Allowances(percent, 0));

    private async Task<int> StartAsync(int quantity) =>
        (await _store.StartAsync(_shop, Colm, Guid.NewGuid(), new OrderEntry(_spf30, quantity))).OrderId!.Value;

    private async Task<DraftOrderStatus> OverrideAsync(
        int order, decimal price, LocationOrderState state = LocationOrderState.Draft) =>
        (await _store.OverridePriceAsync(
            new PriceOverrideRequest(_shop, Colm, order, _spf30, price, "Match local competitor", state))).Status;

    private async Task<DraftOrderStatus> RemoveAsync(int order, LocationOrderState state = LocationOrderState.Draft) =>
        (await _store.RemoveOverrideAsync(_shop, Colm, order, _spf30, state)).Status;

    private async Task<DraftOrderStatus> SubmitAsync(int order, decimal quantity, decimal price) =>
        (await _store.SubmitAsync(_shop, Colm, order, [new ReviewedLine(_spf30, quantity, price)])).Status;

    private async Task SetQuantityAsync(int order, decimal quantity, UnitOfMeasure unit) => Assert.Equal(
        DraftOrderStatus.Done,
        (await _store.SetLineAsync(new SetLineRequest(_shop, Colm, order, new OrderEntry(_spf30, quantity, unit)))).Status);

    private async Task<DraftOrderLine> ReadLineAsync(int order) =>
        Assert.Single((await _store.ReadAsync(_shop, Colm, order)).Order!.Lines);

    private Task<LocationOrderLine> ReadStoredAsync(int order) =>
        _db.LocationOrderLines.AsNoTracking().SingleAsync(line => line.OrderId == order);

    private Task SetPriceAsync(decimal price) => _db.CatalogItems.Where(item => item.Id == _spf30)
        .ExecuteUpdateAsync(item => item.SetProperty(i => i.UnitPrice, price));

    private Task SetStateAsync(int order, LocationOrderState state) => _db.LocationOrders.Where(o => o.Id == order)
        .ExecuteUpdateAsync(o => o.SetProperty(x => x.State, state));
}

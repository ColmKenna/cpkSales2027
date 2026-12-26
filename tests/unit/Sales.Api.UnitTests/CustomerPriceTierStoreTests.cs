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

public sealed class CustomerPriceTierStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private PriceTierStore _tiers = null!;
    private CustomerPriceTierStore _store = null!;
    private RepProductStore _products = null!;
    private CoverageStore _coverage = null!;
    private DraftOrderStore _orders = null!;
    private int _murphy;
    private int _shop;
    private int _annex;
    private int _otherShop;
    private Guid _spf30;
    private Guid _balm;
    private int _tierA;
    private int _suncare;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _tiers = new PriceTierStore(_db);
        _store = new CustomerPriceTierStore(_db, _tiers);
        _products = new RepProductStore(_db, TimeProvider.System);

        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        _murphy = (await customers.AddAsync("Murphy Group"))!.Id;
        int other = (await customers.AddAsync("Byrne Group"))!.Id;
        _shop = (await customers.AddLocationAsync(_murphy, "Shop", town)).Location!.Id;
        _annex = (await customers.AddLocationAsync(_murphy, "Annex", town)).Location!.Id;
        _otherShop = (await customers.AddLocationAsync(other, "Shop", town)).Location!.Id;
        _coverage = new CoverageStore(_db, geography, new RepStore(_db), TimeProvider.System);
        _orders = new DraftOrderStore(_db, _coverage, _products, TestCutOff.FarAway(), TimeProvider.System);
        await AssignAsync(Colm);

        var catalog = new CatalogStore(_db, TimeProvider.System);
        _spf30 = (await catalog.TryAddAsync("SUN-200", "SPF30", 12m)).Item!.Id;
        _balm = (await catalog.TryAddAsync("SUN-300", "Balm", 10m)).Item!.Id;
        _tierA = (await _tiers.AddAsync("Tier A", 10m))!.Id;
        _suncare = (await _tiers.AddAsync("Suncare Deal", null))!.Id;
        await FixAsync(_suncare, _spf30, 8.50m);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_GiveEveryLocationTheLowestPrice_When_ACustomerHasSeveralTiers()
    {
        await SetAsync([_tierA, _suncare], []);

        // The fixed price is not discounted again, and the tier that is lowest differs by product.
        foreach (int location in new[] { _shop, _annex })
            Assert.Equal([(8.50m, true), (9m, true)], await PricesAsync(location));
        Assert.Equal([(12m, false), (10m, false)], await PricesAsync(_otherShop));
        Assert.Equal([(12m, false), (10m, false)], await PricesAsync(null));

        await SetAsync([_suncare], [_tierA, _suncare]);
        Assert.Equal([(8.50m, true), (10m, false)], await PricesAsync(_shop));
        await SetAsync([], [_suncare]);
        Assert.Equal([(12m, false), (10m, false)], await PricesAsync(_shop));
    }

    [Fact]
    public async Task Should_KeepTheBasePrice_When_NoTierIsBelowIt()
    {
        await FixAsync(_suncare, _balm, 10m);
        await FixAsync(_suncare, _spf30, 15m);
        await SetAsync([_suncare], []);
        Assert.Equal([(12m, false), (10m, false)], await PricesAsync(_shop));
    }

    [Fact]
    public async Task Should_PriceReplacements_When_TheProductTheyReplaceIsRead()
    {
        await SetAsync([_tierA], []);
        await _db.CatalogItems.Where(item => item.Id == _spf30)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.Discontinuing));
        _db.ProductReplacements.Add(new ProductReplacement { ProductId = _spf30, ReplacementId = _balm });
        await _db.SaveChangesAsync();

        RepProduct leaving = Assert.Single(await _products.ReadAtAsync(_shop, Colm, [_spf30]));
        Assert.Equal((9m, true), Read(Assert.Single(leaving.Replacements)));
        Assert.Equal(9m, (await _products.SearchAsync(Colm, "Balm", locationId: _shop)).Items[0].UnitPrice);
    }

    [Fact]
    public async Task Should_FixTheTierPriceOnSubmitting_When_TheTiersChangeAroundIt()
    {
        int draft = (await _orders.StartAsync(_shop, Colm, Guid.NewGuid(), Entry(_spf30, 2))).OrderId!.Value;
        ReviewedLine[] atBase = [new(_spf30, 2, 12m)], atTier = [new(_spf30, 2, 8.50m)];
        await SetAsync([_tierA, _suncare], []);

        // The draft follows the tiers, so the price that the rep reviewed before is refused.
        Assert.Equal(8.50m, Assert.Single((await ReadAsync(draft)).Lines).UnitPrice);
        Assert.Equal(DraftOrderStatus.Changed, (await _orders.SubmitAsync(_shop, Colm, draft, atBase)).Status);
        Assert.Equal(DraftOrderStatus.Done, (await _orders.SubmitAsync(_shop, Colm, draft, atTier)).Status);

        await SetAsync([_tierA], [_tierA, _suncare]);
        Assert.Equal(8.50m, Assert.Single((await ReadAsync(draft)).Lines).UnitPrice);

        // A product that is added now gets the price of now.
        Assert.Equal(DraftOrderStatus.Changed, (await AddAsync(10m)).Status);
        Assert.Equal(DraftOrderStatus.Done, (await AddAsync(9m)).Status);
        Assert.Equal([9m, 8.50m], (await ReadAsync(draft)).Lines.Select(line => line.UnitPrice!.Value));

        Task<DraftOrderResult> AddAsync(decimal seen) =>
            _orders.SetLineAsync(_shop, Colm, draft, Entry(_balm, 1), LocationOrderState.Pending, seen);
    }

    [Fact]
    public async Task Should_ShowPricesOnlyToRepsWithBusinessThere_When_TheLocationMoves()
    {
        Assert.True(await _orders.CanSeePricesAsync(_shop, Colm));
        Assert.False(await _orders.CanSeePricesAsync(_shop, Aoife));
        await AssignAsync(Aoife);
        Assert.True(await _orders.CanSeePricesAsync(_shop, Aoife));
        Assert.False(await _orders.CanSeePricesAsync(_shop, Colm));

        // An order can still be changed by the rep who took it.
        await AssignAsync(Colm);
        await _orders.StartAsync(_shop, Colm, Guid.NewGuid(), Entry(_spf30, 1));
        await AssignAsync(Aoife);
        Assert.True(await _orders.CanSeePricesAsync(_shop, Colm));
    }

    [Fact]
    public async Task Should_ShowTheTiersOwnProductsAndOthers_When_ReadingTheSample()
    {
        // Enough products that sort first, one that cannot be ordered, and one whose fixed price is out of use.
        var fillers = Enumerable.Range(0, 12)
            .Select(i => CatalogItem.Create(Guid.NewGuid(), $"AAA-{i:00}", $"Filler {i}", 5m)).ToArray();
        CatalogItem retired = CatalogItem.Create(Guid.NewGuid(), "AAA-RETIRED", "Retired", 5m);
        _db.CatalogItems.AddRange([.. fillers, retired]);
        await _db.SaveChangesAsync();
        await _db.CatalogItems.Where(item => item.Id == retired.Id)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.Unavailable));
        await FixAsync(_suncare, retired.Id, 1m);
        await FixAsync(_suncare, _balm, 1m);
        await _db.CatalogItems.Where(item => item.Id == _balm)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, UnitOfMeasure.Kilogram));

        Assert.Empty((await _store.FindAsync(_murphy))!.Sample);
        await SetAsync([_tierA, _suncare], []);
        CustomerPriceTiers found = (await _store.FindAsync(_murphy))!;

        Assert.Equal(("Murphy Group", 2), (found.Customer.Name, found.LocationCount));
        Assert.Equal(["Suncare Deal", "Tier A"], found.Tiers.Select(tier => tier.Name));
        Assert.Equal([_suncare, _tierA], found.AssignedIds);
        Assert.Equal(
            [.. fillers.Take(9).Select(item => item.Sku), "SUN-200"], found.Sample.Select(row => row.Product.Sku));
        CustomerPrice filler = found.Sample[0].Customer, spf30 = found.Sample[^1].Customer;
        Assert.Equal((4.50m, "Tier A"), (filler.Price, filler.TierName));
        Assert.Equal((8.50m, "Suncare Deal"), (spf30.Price, spf30.TierName));
        Assert.Equal([new("Suncare Deal", 8.50m), new("Tier A", 10.80m)], spf30.Candidates);
    }

    [Fact]
    public async Task Should_SaveNothing_When_TheChangeCannotBeMade()
    {
        await SetAsync([_tierA], []);

        Assert.Equal(SetCustomerPriceTiersStatus.TiersChanged, await _store.SetAsync(_murphy, [_suncare], []));
        Assert.Equal(SetCustomerPriceTiersStatus.UnknownTier, await _store.SetAsync(_murphy, [_suncare, 999], [_tierA]));
        Assert.Equal(SetCustomerPriceTiersStatus.CustomerNotFound, await _store.SetAsync(999, [_tierA], []));
        Assert.Null(await _store.FindAsync(999));
        Assert.Equal([_tierA], (await _store.FindAsync(_murphy))!.AssignedIds);

        // Repeating a change that was saved is fine, and so is naming a tier twice.
        await SetAsync([_tierA, _tierA], []);
        await SetAsync([_suncare, _suncare], [_tierA]);
        Assert.Equal([_suncare], (await _store.FindAsync(_murphy))!.AssignedIds);
    }

    private static OrderEntry Entry(Guid product, decimal quantity) => new(product, quantity, UnitOfMeasure.Each);

    private static (decimal, bool) Read(RepProduct product) => (product.UnitPrice, product.UnitPrice < product.BasePrice);

    private async Task<DraftOrder> ReadAsync(int order) => (await _orders.ReadAsync(_shop, Colm, order)).Order!;

    private async Task SetAsync(int[] tiers, int[] replaces) =>
        Assert.Equal(SetCustomerPriceTiersStatus.Saved, await _store.SetAsync(_murphy, tiers, replaces));

    /// <summary>What SPF30 and the balm cost at a location, and whether a tier gives that price.</summary>
    private async Task<(decimal, bool)[]> PricesAsync(int? location) =>
    [
        .. (await _products.ReadAtAsync(location, Colm, [_spf30, _balm]))
            .OrderBy(product => product.Sku, StringComparer.Ordinal).Select(Read)
    ];

    private async Task FixAsync(int tier, Guid product, decimal price)
    {
        TierPrice now = Assert.Single((await _tiers.PriceAsync(tier, [product]))!.Prices);
        Assert.Equal(ChangePriceTierStatus.Saved, await _tiers.SetTermsAsync(
            tier, [new TierTermsChange(product, new TierTerms(price, null), now.Product.Measure.Unit, now.Own)]));
    }

    private async Task AssignAsync(string rep)
    {
        var place = new PlaceKey(CoverageLevel.Location, _shop);
        AssignmentImpact impact = (await _coverage.PreviewAsync(place, rep))!;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(place, new StaffMember(rep, rep, null), "manager",
            [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }
}

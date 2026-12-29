using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class SnapshotPricingTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private static readonly DateTimeOffset Morning = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Morning);
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private BusinessCalendar _calendar = null!;
    private CatalogStore _catalog = null!;
    private ProductStore _products = null!;
    private RepProductStore _repProducts = null!;
    private PromotionStore _promotions = null!;
    private SnapshotPricingStore _store = null!;
    private int _customer;
    private int _shop;
    private Guid _visibleA;
    private Guid _visibleB;
    private Guid _restricted;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _calendar = new BusinessCalendar(_clock);
        _catalog = new CatalogStore(_db, _clock);
        _products = new ProductStore(_db, _clock);
        _repProducts = new RepProductStore(_db, _clock);
        _promotions = new PromotionStore(_db, _clock);

        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Arklow", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        _customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(_customer, "Murphy's", town)).Location!.Id;

        var coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, _shop), new StaffMember(Colm, "Colm", null), "manager",
            [new ExpectedMove(null, 1)]));
        await new RepAllowanceStore(_db, new RepStore(_db))
            .SetAsync(new StaffMember(Colm, "Colm", null), new Allowances(15m, 5));

        _visibleA = (await _catalog.TryAddAsync("VIS-A", "Visible A", 10m)).Item!.Id;
        _visibleB = (await _catalog.TryAddAsync("VIS-B", "Visible B", 12m)).Item!.Id;
        _restricted = (await _catalog.TryAddAsync("RES-1", "Restricted", 14m)).Item!.Id;
        await RestrictAsync(_restricted);

        var drafts = new DraftOrderStore(_db, coverage, _repProducts, TestCutOff.At(17, _clock), _clock);
        _store = new SnapshotPricingStore(_db, drafts, _calendar);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_IncludeVisibleTierProductsAndLiveOrNextDayPromotions_When_ReadingSnapshotPricing()
    {
        int tierId = (await new PriceTierStore(_db).AddAsync("Gold", null))!.Id;
        _db.CustomerPriceTiers.Add(new CustomerPriceTier { CustomerId = _customer, TierId = tierId });
        _db.PriceTierProducts.AddRange(
            new PriceTierProduct
            {
                TierId = tierId, ProductId = _visibleA, FixedPrice = 8m, BasePriceWhenSet = 10m,
                Unit = UnitOfMeasure.Each
            },
            new PriceTierProduct
            {
                TierId = tierId, ProductId = _restricted, FixedPrice = 9m, BasePriceWhenSet = 14m,
                Unit = UnitOfMeasure.Each
            });
        await _db.SaveChangesAsync();

        DateOnly today = _calendar.Today;
        int live = (await _promotions.AddSpendThresholdAsync("Live", 50m, 5m)).Id!.Value;
        int tomorrow = (await _promotions.AddSpendThresholdAsync(
            "Tomorrow", 60m, 6m, new NewReach(today.AddDays(1), null, [], []))).Id!.Value;
        int later = (await _promotions.AddSpendThresholdAsync(
            "Later", 70m, 7m, new NewReach(today.AddDays(2), null, [], []))).Id!.Value;
        int ended = (await _promotions.AddSpendThresholdAsync("Ended", 80m, 8m)).Id!.Value;
        await _promotions.EndAsync(ended);

        IReadOnlyList<CountableProduct> countable = await _repProducts.ReadCountableAsync(Colm);
        ILookup<int, int> tiersOf = await _store.ReadTiersOfAsync([_customer], CancellationToken.None);
        Assert.Equal([tierId], tiersOf[_customer]);

        SnapshotPricing pricing = await _store.ReadAsync(Colm, [_customer], tiersOf, countable, CancellationToken.None);
        Assert.Equal((15m, 5, 5m), (pricing.DiscountPercent, pricing.FreePerMonth, pricing.FreeRemaining));
        SnapshotPriceTier tier = Assert.Single(pricing.PriceTiers);
        Assert.Equal([_visibleA], tier.Products.Select(product => product.ProductId));

        int[] ids = [.. pricing.Promotions.Select(promotion => promotion.Id)];
        Assert.Contains(live, ids);
        Assert.Contains(tomorrow, ids);
        Assert.DoesNotContain(later, ids);
        Assert.DoesNotContain(ended, ids);
    }

    [Fact]
    public async Task Should_ExcludeArchivedRangesAndInaccessiblePromotions_When_ReadingSnapshotPricing()
    {
        var ranges = new ProductRangeStore(_db);
        int activeRange = (await ranges.CreateAsync("Active Range", new HashSet<Guid> { _visibleA, _restricted })).Range!.Id;
        int archivedRange = (await ranges.CreateAsync("Archived Range", new HashSet<Guid> { _visibleB })).Range!.Id;
        int archivedMixRange = (await ranges.CreateAsync("Archived Mix", new HashSet<Guid> { _visibleA, _visibleB })).Range!.Id;

        var categories = new CategoryStore(_db);
        int parentCategory = (await categories.AddAsync("Parent", null)).Category!.Id;
        int childCategory = (await categories.AddAsync("Child", parentCategory)).Category!.Id;
        await _db.CatalogItems.Where(item => item.Id == _visibleA || item.Id == _restricted)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, childCategory));

        int activeBxg = (await _promotions.AddAsync(new NewPromotion(
            "Active Range BXG", null, activeRange, 5m, UnitOfMeasure.Each,
            _visibleB, 1m, UnitOfMeasure.Each, 0m, null))).Id!.Value;
        int archivedBxg = (await _promotions.AddAsync(new NewPromotion(
            "Archived Range BXG", null, archivedRange, 5m, UnitOfMeasure.Each,
            _visibleA, 1m, UnitOfMeasure.Each, 0m, null))).Id!.Value;
        int restrictedRewardBxg = (await _promotions.AddAsync(new NewPromotion(
            "Restricted Reward BXG", _visibleA, null, 5m, UnitOfMeasure.Each,
            _restricted, 1m, UnitOfMeasure.Each, 0m, null))).Id!.Value;

        int categoryMix = (await _promotions.AddMixAndMatchAsync(
            new NewMixAndMatch("Category Mix", 2, 15m, null, parentCategory, []))).Id!.Value;
        int archivedMix = (await _promotions.AddMixAndMatchAsync(
            new NewMixAndMatch("Archived Mix", 2, 15m, archivedMixRange, null, []))).Id!.Value;
        int restrictedMix = (await _promotions.AddMixAndMatchAsync(
            new NewMixAndMatch("Restricted Mix", 2, 20m, null, null, [_restricted]))).Id!.Value;

        int visibleBundle = (await _promotions.AddBundleAsync("Visible Bundle", 18m,
            [new(_visibleA, 1m, UnitOfMeasure.Each), new(_visibleB, 1m, UnitOfMeasure.Each)])).Id!.Value;
        int restrictedBundle = (await _promotions.AddBundleAsync("Restricted Bundle", 18m,
            [new(_visibleA, 1m, UnitOfMeasure.Each), new(_restricted, 1m, UnitOfMeasure.Each)])).Id!.Value;

        await _db.ProductRanges.Where(range => range.Id == archivedRange || range.Id == archivedMixRange)
            .ExecuteUpdateAsync(range => range.SetProperty(r => r.IsArchived, true));

        IReadOnlyList<CountableProduct> countable = await _repProducts.ReadCountableAsync(Colm);
        ILookup<int, int> tiersOf = await _store.ReadTiersOfAsync([_customer], CancellationToken.None);
        SnapshotPricing pricing = await _store.ReadAsync(Colm, [_customer], tiersOf, countable, CancellationToken.None);

        Dictionary<int, SnapshotPromotion> byId = pricing.Promotions.ToDictionary(promotion => promotion.Id);
        Assert.Contains(activeBxg, byId.Keys);
        Assert.Equal([_visibleA], byId[activeBxg].ProductIds);
        Assert.Equal(_visibleB, byId[activeBxg].RewardId);
        Assert.DoesNotContain(archivedBxg, byId.Keys);
        Assert.DoesNotContain(restrictedRewardBxg, byId.Keys);

        Assert.Contains(categoryMix, byId.Keys);
        Assert.Equal([_visibleA], byId[categoryMix].ProductIds);
        Assert.DoesNotContain(archivedMix, byId.Keys);
        Assert.DoesNotContain(restrictedMix, byId.Keys);

        Assert.Contains(visibleBundle, byId.Keys);
        Assert.Equal(2, byId[visibleBundle].BundleItems.Count);
        Assert.DoesNotContain(restrictedBundle, byId.Keys);
    }

    private async Task RestrictAsync(Guid product)
    {
        var group = new RestrictionGroup { Name = $"Group {product}", NormalizedName = $"GROUP {product}" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await _products.SetRestrictionGroupAsync(product, group.Id);
    }
}

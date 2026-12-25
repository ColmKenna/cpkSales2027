using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class PromotionOverlapsTests : IAsyncLifetime
{
    private const UnitOfMeasure Each = UnitOfMeasure.Each;

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CatalogStore _catalog = null!;
    private PromotionStore _promotions = null!;
    private Guid _spf30;
    private Guid _spf50;
    private Guid _aftersun;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _catalog = new CatalogStore(_db, _clock);
        _spf30 = (await _catalog.TryAddAsync("SPF-30", "SPF30", 10m)).Item!.Id;
        _spf50 = (await _catalog.TryAddAsync("SPF-50", "SPF50", 12m)).Item!.Id;
        _aftersun = (await _catalog.TryAddAsync("AFT-1", "Aftersun", 8m)).Item!.Id;
        _promotions = new PromotionStore(_db, _clock);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Theory]
    [InlineData(10, 3, true)]
    [InlineData(10, 2, true)] // They save the same, and the older one goes first.
    [InlineData(10, 1, false)]
    [InlineData(5, 3, true)]
    [InlineData(11, 3, false)] // Ten earn the new one only.
    public async Task Should_AskFirst_When_AnotherRewardIsWorthAsMuch(int buy, int get, bool isBeaten)
    {
        int other = await SaveAsync(_promotions.AddAsync(Reward("Old", buy, get)));

        AddPromotionResult result = await _promotions.AddAsync(Reward("New", 10m, 2m), seen: []);

        Assert.Equal(isBeaten ? AddPromotionStatus.Beaten : AddPromotionStatus.Added, result.Status);
        if (!isBeaten)
            return;
        PromotionOverlap overlap = Assert.Single(result.Overlaps!);
        Assert.Equal((other, "Old", get * (10 / buy) * 8m, 16m),
            (overlap.Promotion.Id, overlap.Promotion.Terms.Name, overlap.Saving, overlap.AddedSaving));
        Assert.Equal(new OrderedProduct("SPF30", 10m, Each), Assert.Single(overlap.Order));
        Assert.Single((await _promotions.ListAsync()).Items);

        // Another promotion that the caller has not seen asks again.
        int second = await SaveAsync(_promotions.AddAsync(Reward("Better", 10m, 9m)));
        result = await _promotions.AddAsync(Reward("New", 10m, 2m), seen: [other]);
        Assert.Equal([second, other], result.Overlaps!.Select(found => found.Promotion.Id));
        Assert.Equal(AddPromotionStatus.Added,
            (await _promotions.AddAsync(Reward("New", 10m, 2m), seen: [second, other])).Status);
    }

    [Fact]
    public async Task Should_CompareBundlesWithOtherShapes_When_TheyShareAProduct()
    {
        await _promotions.AddAsync(Reward("One free", 1m, 1m));
        NewBundleItem[] items = [new(_spf30, 1m, Each), new(_aftersun, 1m, Each)];

        PromotionOverlap overlap = Assert.Single((await _promotions.AddBundleAsync("Pair", 15m, items, seen: [])).Overlaps!);
        Assert.Equal((8m, 3m, 0), (overlap.Saving, overlap.AddedSaving, overlap.Others));
        Assert.Equal(["Aftersun", "SPF30"], overlap.Order.Select(product => product.Name).Order());
        Assert.Equal(AddPromotionStatus.Added, (await _promotions.AddBundleAsync("Pair", 9m, items, seen: [])).Status);

        // The bundle needs Aftersun too, so three SPF30 get nothing from it.
        overlap = Assert.Single((await _promotions.AddMixAndMatchAsync(Mix("Any 3", 28m, [_spf30, _spf50]), seen: [])).Overlaps!);
        Assert.Equal(("One free", 24m, 2m), (overlap.Promotion.Terms.Name, overlap.Saving, overlap.AddedSaving));
    }

    [Fact]
    public async Task Should_CountTheProductsThatItLosesOn_When_ItIsForMany()
    {
        int range = (await new ProductRangeStore(_db).CreateAsync("SPF", new HashSet<Guid> { _spf30, _spf50 })).Range!.Id;
        int category = (await new CategoryStore(_db).AddAsync("Suncare", null)).Category!.Id;
        await _db.CatalogItems.Where(item => item.Id == _spf30 || item.Id == _spf50 || item.Id == _aftersun)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, category));
        await SaveAsync(_promotions.AddMixAndMatchAsync(new NewMixAndMatch("Range", 3, 20m, range, null, [])));

        // Three Aftersun cost 24, and earn only the new one.
        AddPromotionResult result = await _promotions.AddMixAndMatchAsync(
            new NewMixAndMatch("Category", 3, 21m, null, category, []), seen: []);
        PromotionOverlap overlap = Assert.Single(result.Overlaps!);
        Assert.Equal("SPF30", Assert.Single(overlap.Order).Name);
        Assert.Equal((10m, 9m, 2, 1), (overlap.Saving, overlap.AddedSaving, overlap.Others, overlap.OthersBeaten));

        // The other way round, the category's offer covers everything in the range.
        await SaveAsync(_promotions.AddMixAndMatchAsync(new NewMixAndMatch("Category", 3, 18m, null, category, [])));
        result = await _promotions.AddAsync(Reward("From range", 3m, 1m) with { TriggerProductId = null, TriggerRangeId = range }, seen: []);
        Assert.Equal([("Category", 1, 1), ("Range", 1, 1)],
            result.Overlaps!.Select(found => (found.Promotion.Terms.Name, found.Others, found.OthersBeaten)));

        // An archived range has no offers.
        await _db.ProductRanges.ExecuteUpdateAsync(r => r.SetProperty(x => x.IsArchived, true));
        result = await _promotions.AddMixAndMatchAsync(Mix("Listed", 21m, [_spf30, _spf50]), seen: []);
        Assert.Equal("Category", Assert.Single(result.Overlaps!).Promotion.Terms.Name);
    }

    [Fact]
    public async Task Should_PutTheRewardOnTheOrder_When_ItHasALowerPrice()
    {
        await _promotions.AddAsync(Reward("Old", 4m, 1m));
        AddPromotionResult result = await _promotions.AddAsync(Reward("New", 4m, 2m) with { RewardPrice = 5m }, seen: []);
        PromotionOverlap overlap = Assert.Single(result.Overlaps!);
        Assert.Equal([("SPF30", 4m), ("Aftersun", 2m)], overlap.Order.Select(product => (product.Name, product.Quantity)));
        Assert.Equal((8m, 6m), (overlap.Saving, overlap.AddedSaving));

        // More of the same product has to be paid for on top of what earns it.
        result = await _promotions.AddAsync(
            Reward("Same", 4m, 1m) with { RewardProductId = _spf30, RewardPrice = 5m }, seen: []);
        overlap = Assert.Single(result.Overlaps!);
        Assert.Equal((5m, 8m, 5m), (Assert.Single(overlap.Order).Quantity, overlap.Saving, overlap.AddedSaving));

        // No order gets the old one while nobody can order its reward.
        await _db.CatalogItems.Where(item => item.Id == _aftersun)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.TemporarilyUnavailable));
        Assert.Equal(AddPromotionStatus.Added, (await _promotions.AddAsync(
            Reward("Same", 4m, 1m) with { RewardProductId = _spf30, RewardPrice = 5m }, seen: [])).Status);
    }

    [Fact]
    public async Task Should_UseAQuantityThatCanBeOrdered_When_TheProductIsSoldByMeasure()
    {
        await _db.CatalogItems.Where(item => item.Id == _spf30).ExecuteUpdateAsync(item => item
            .SetProperty(i => i.Unit, UnitOfMeasure.Kilogram)
            .SetProperty(i => i.MinimumQuantity, 1m)
            .SetProperty(i => i.QuantityStep, 0.5m));
        await _promotions.AddAsync(Reward("Old", 1m, 3m) with { TriggerUnit = UnitOfMeasure.Kilogram });

        AddPromotionResult result = await _promotions.AddAsync(
            Reward("New", 1.2m, 2m) with { TriggerUnit = UnitOfMeasure.Kilogram }, seen: []);
        Assert.Equal(new OrderedProduct("SPF30", 1.5m, UnitOfMeasure.Kilogram), Assert.Single(Assert.Single(result.Overlaps!).Order));
    }

    [Theory]
    [InlineData(500, 30, true)]
    [InlineData(400, 25, true)]
    [InlineData(400, 24, false)]
    [InlineData(501, 30, false)]
    public async Task Should_CompareThresholdsOnlyWithEachOther_When_OneTakesAsMuchOff(int spend, int discount, bool isBeaten)
    {
        await _promotions.AddAsync(Reward("Not a threshold", 1m, 90m));
        await _promotions.AddSpendThresholdAsync("Old", spend, discount);

        AddPromotionResult result = await _promotions.AddSpendThresholdAsync("New", 500m, 25m, seen: []);

        Assert.Equal(isBeaten ? AddPromotionStatus.Beaten : AddPromotionStatus.Added, result.Status);
        if (isBeaten)
        {
            PromotionOverlap overlap = Assert.Single(result.Overlaps!);
            Assert.Equal((500m, (decimal)discount, 25m), (overlap.Spend!.Value, overlap.Saving, overlap.AddedSaving));
            Assert.Empty(overlap.Order);
        }

        // A threshold comes on top of other offers, so it beats none of them.
        Assert.Equal(AddPromotionStatus.Added, (await _promotions.AddAsync(
            Reward("Other product", 1m, 1m) with { TriggerProductId = _spf50 }, seen: [])).Status);
    }

    [Theory]
    [InlineData(1, 9, false)]
    [InlineData(1, 10, true)]
    [InlineData(20, null, true)]
    [InlineData(21, null, false)]
    public async Task Should_AskOnlyForSharedDays_When_BothHaveAPeriod(int start, int? end, bool isBeaten)
    {
        await _promotions.AddAsync(Reward("Old", 10m, 3m),
            new NewReach(new(2027, 1, start), end is { } last ? new DateOnly(2027, 1, last) : null, [], []));

        Assert.Equal(isBeaten ? AddPromotionStatus.Beaten : AddPromotionStatus.Added, (await _promotions.AddAsync(
            Reward("New", 10m, 2m), new NewReach(new(2027, 1, 10), new(2027, 1, 20), [], []), [])).Status);
    }

    [Fact]
    public async Task Should_AskOnlyForSharedCustomers_When_BothHaveAnAudience()
    {
        var customers = new CustomerStore(_db);
        int murphy = (await customers.AddAsync("Murphy"))!.Id, byrne = (await customers.AddAsync("Byrne"))!.Id;
        var tiers = new PriceTierStore(_db);
        int gold = (await tiers.AddAsync("Gold", 0m))!.Id, silver = (await tiers.AddAsync("Silver", 0m))!.Id;
        _db.CustomerPriceTiers.Add(new CustomerPriceTier { CustomerId = murphy, TierId = gold });
        await _db.SaveChangesAsync();
        int forGold = await SaveAsync(_promotions.AddAsync(Reward("Gold", 10m, 3m), Tier(gold)));

        Assert.True(await IsBeatenAsync(NewReach.Everyone));
        Assert.True(await IsBeatenAsync(Tier(gold)));
        Assert.False(await IsBeatenAsync(Tier(silver)));
        Assert.True(await IsBeatenAsync(Named(murphy)));
        Assert.False(await IsBeatenAsync(Named(byrne)));

        // Someone who has both tiers brings them together.
        _db.CustomerPriceTiers.Add(new CustomerPriceTier { CustomerId = murphy, TierId = silver });
        await _db.SaveChangesAsync();
        Assert.True(await IsBeatenAsync(Tier(silver)));

        await _promotions.EndAsync(forGold);
        Assert.False(await IsBeatenAsync(NewReach.Everyone));
        await _promotions.AddAsync(Reward("Named", 10m, 3m), Named(murphy));
        Assert.True(await IsBeatenAsync(Tier(silver)));
        Assert.True(await IsBeatenAsync(Named(byrne, murphy)));
        Assert.False(await IsBeatenAsync(Named(byrne)));

        static NewReach Tier(int id) => new(null, null, [id], []);
        static NewReach Named(params int[] ids) => new(null, null, [], ids);

        // Ends what it adds, so that nothing is in the way of the next one.
        async Task<bool> IsBeatenAsync(NewReach reach)
        {
            AddPromotionResult result = await _promotions.AddAsync(Reward("New", 10m, 2m), reach, []);
            if (result.Id is { } id)
                await _promotions.EndAsync(id);
            return result.Status == AddPromotionStatus.Beaten;
        }
    }

    /// <summary>Buy SPF30, get Aftersun free.</summary>
    private NewPromotion Reward(string name, decimal buy, decimal get) =>
        new(name, _spf30, null, buy, Each, _aftersun, get, Each, 0m, null);

    private static NewMixAndMatch Mix(string name, decimal price, Guid[] products) => new(name, 3, price, null, null, products);

    private static async Task<int> SaveAsync(Task<AddPromotionResult> added) => (await added).Id!.Value;
}

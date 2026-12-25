using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Pricing;

namespace Sales.Api.UnitTests;

public sealed class PriceTierStoreTests : IAsyncLifetime
{
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private PriceTierStore _store = null!;
    private Guid _spf30;
    private Guid _balm;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _store = new PriceTierStore(_db);
        var catalog = new CatalogStore(_db, TimeProvider.System);
        _spf30 = (await catalog.TryAddAsync("SUN-200", "SPF30", 10m)).Item!.Id;
        _balm = (await catalog.TryAddAsync("SUN-300", "Balm", 12.35m)).Item!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Theory]
    [InlineData("12.35", "10", "11.12")] // 11.115 rounds up to a whole cent.
    [InlineData("10", "33.33", "6.67")]
    [InlineData("0.01", "99.99", "0.01")] // Never free.
    public void Should_RoundToWholeCents_When_TakingAPercentOff(string basePrice, string percent, string expected) =>
        Assert.Equal(Read(expected), TierPricing.Resolve(
            Read(basePrice), UnitOfMeasure.Each, Read(percent), TierTerms.None, null));

    [Fact]
    public async Task Should_TakeThePercentOffEveryProductButTheOverridden_When_TheTierIsAPercentage()
    {
        int tier = await AddAsync("Tier A", 10m);
        await SetAsync(tier, _spf30, new TierTerms(8.50m, null));
        Assert.Equal([8.50m, 11.12m], await PricesAsync(tier, _spf30, _balm));

        // Another % replaces the default instead of adding to it, and 0 means no discount.
        await SetAsync(tier, _balm, new TierTerms(null, 20m));
        Assert.Equal([8.50m, 9.88m], await PricesAsync(tier, _spf30, _balm));
        await SetAsync(tier, _balm, new TierTerms(null, 0m));
        Assert.Equal([8.50m, 12.35m], await PricesAsync(tier, _spf30, _balm));

        await SetAsync(tier, _spf30, TierTerms.None);
        Assert.Equal([9m, 12.35m], await PricesAsync(tier, _spf30, _balm));
        PriceTierPrices details = (await _store.FindAsync(tier, null))!;
        Assert.Equal(1, details.Tier.ProductCount);
        Assert.Equal(_balm, Assert.Single(details.Prices).Product.Id);
    }

    [Fact]
    public async Task Should_FallBackToBasePrice_When_AProductIsNotOnThePriceList()
    {
        int tier = await AddAsync("Suncare Deal", null);
        await SetAsync(tier, _spf30, new TierTerms(9m, null));

        Assert.Equal([9m, 12.35m], await PricesAsync(tier, _spf30, _balm));
        Assert.Equal(ChangePriceTierStatus.WrongKind, await _store.SetPercentOffAsync(tier, 10m));
        Assert.Equal(ChangePriceTierStatus.WrongKind, await _store.SetTermsAsync(
            tier, [Change(_balm, new TierTerms(null, 10m), TierTerms.None)]));
    }

    [Fact]
    public async Task Should_FollowTheBasePriceAndTheDefault_When_EitherChanges()
    {
        int tier = await AddAsync("Tier A", 10m);
        await SetAsync(tier, _spf30, new TierTerms(8.50m, null));
        await new ProductStore(_db, TimeProvider.System).ChangeBasePriceAsync(_balm, 20m, 12.35m);
        await new ProductStore(_db, TimeProvider.System).ChangeBasePriceAsync(_spf30, 20m, 10m);
        Assert.Equal([8.50m, 18m], await PricesAsync(tier, _spf30, _balm));

        Assert.Equal(ChangePriceTierStatus.Saved, await _store.SetPercentOffAsync(tier, 25m));
        Assert.Equal([8.50m, 15m], await PricesAsync(tier, _spf30, _balm));
    }

    [Fact]
    public async Task Should_IgnoreAFixedPriceButNotAPercent_When_TheProductChangedUnit()
    {
        int tier = await AddAsync("Tier A", 10m);
        await SetAsync(tier, _spf30, new TierTerms(8.50m, null));
        await SetAsync(tier, _balm, new TierTerms(null, 20m));
        await _db.CatalogItems.Where(item => item.Id == _spf30 || item.Id == _balm)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, UnitOfMeasure.Kilogram));
        Assert.Equal([9m, 9.88m], await PricesAsync(tier, _spf30, _balm));

        var same = new TierTerms(8.50m, null);
        Assert.Equal(ChangePriceTierStatus.UnitChanged, await _store.SetTermsAsync(tier, [Change(_spf30, same, same)]));
        // The same amount for the new unit is a change.
        Assert.Equal(ChangePriceTierStatus.Saved, await _store.SetTermsAsync(
            tier, [new TierTermsChange(_spf30, same, UnitOfMeasure.Kilogram, same)]));
        Assert.Equal([8.50m, 9.88m], await PricesAsync(tier, _spf30, _balm));
    }

    [Fact]
    public async Task Should_SaveNothing_When_AnyOfTheProductsCannotBeSaved()
    {
        int tier = await AddAsync("Tier A", 10m);
        TierTerms eight = new(8m, null), seven = new(7m, null);
        await SetAsync(tier, _spf30, eight);

        // Another reader set 8 since this one saw no price for it.
        Assert.Equal(ChangePriceTierStatus.TermsChanged, await _store.SetTermsAsync(
            tier, [Change(_balm, seven, TierTerms.None), Change(_spf30, seven, TierTerms.None)]));
        Assert.Equal(ChangePriceTierStatus.NotFound, await _store.SetTermsAsync(
            tier, [Change(_balm, seven, TierTerms.None), Change(Guid.NewGuid(), seven, TierTerms.None)]));
        Assert.Equal([8m, 11.12m], await PricesAsync(tier, _spf30, _balm));

        // Repeating a change that was saved is fine.
        Assert.Equal(ChangePriceTierStatus.Saved, await _store.SetTermsAsync(tier, [Change(_spf30, eight, TierTerms.None)]));
    }

    [Fact]
    public async Task Should_KeepNamesUnique_When_CaseDiffers()
    {
        int tier = await AddAsync("Tier A", 10m), other = await AddAsync("Suncare Deal", null);
        Assert.Null(await _store.AddAsync("TIER A", null));
        Assert.Equal(ChangePriceTierStatus.DuplicateName, await _store.RenameAsync(other, "tier a"));
        Assert.Equal(ChangePriceTierStatus.Saved, await _store.RenameAsync(tier, "TIER A"));
        Assert.Equal(["Suncare Deal", "TIER A"], (await _store.ListAsync()).Select(t => t.Name));
    }

    [Fact]
    public async Task Should_ReadTheProductsInPages_When_TheTierHasMany()
    {
        int tier = await AddAsync("Long list", null);
        var items = Enumerable.Range(0, PriceTierRules.MaxProductsAtOnce + 1)
            .Select(i => CatalogItem.Create(Guid.NewGuid(), $"LONG-{i:000}", $"Item {i}", 5m)).ToArray();
        _db.CatalogItems.AddRange(items);
        _db.PriceTierProducts.AddRange(items.Select(
            item => new PriceTierProduct { TierId = tier, ProductId = item.Id, FixedPrice = 4m }));
        await _db.SaveChangesAsync();

        PriceTierPrices first = (await _store.FindAsync(tier, null))!;
        Assert.Equal((PriceTierRules.MaxProductsAtOnce, "LONG-049"), (first.Prices.Count, first.Next));
        PriceTierPrices last = (await _store.FindAsync(tier, first.Next))!;
        Assert.Equal("LONG-050", Assert.Single(last.Prices).Product.Sku);
        Assert.Null(last.Next);
    }

    [Fact]
    public async Task Should_FindNothing_When_TheTierIsUnknown()
    {
        Assert.Null(await _store.FindAsync(999, null));
        Assert.Null(await _store.PriceAsync(999, [_spf30]));
        Assert.Equal(ChangePriceTierStatus.NotFound, await _store.RenameAsync(999, "Other"));
        Assert.Equal(ChangePriceTierStatus.NotFound, await _store.SetPercentOffAsync(999, 5m));
        Assert.Equal(ChangePriceTierStatus.NotFound, await _store.SetTermsAsync(
            999, [Change(_spf30, new TierTerms(1m, null), TierTerms.None)]));
    }

    // A double is not exact, and an attribute cannot hold a decimal.
    private static decimal Read(string number) => decimal.Parse(number, CultureInfo.InvariantCulture);

    private static TierTermsChange Change(Guid product, TierTerms terms, TierTerms replaces) =>
        new(product, terms, UnitOfMeasure.Each, replaces);

    private async Task<int> AddAsync(string name, decimal? percentOff) => (await _store.AddAsync(name, percentOff))!.Id;

    private async Task SetAsync(int tier, Guid product, TierTerms terms)
    {
        TierTerms current = Assert.Single((await _store.PriceAsync(tier, [product]))!.Prices).Own;
        Assert.Equal(
            ChangePriceTierStatus.Saved, await _store.SetTermsAsync(tier, [Change(product, terms, current)]));
    }

    private async Task<decimal[]> PricesAsync(int tier, params Guid[] products) =>
        [.. (await _store.PriceAsync(tier, products))!.Prices.Select(price => price.Price)];
}

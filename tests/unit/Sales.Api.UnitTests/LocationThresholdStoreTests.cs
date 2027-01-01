using Microsoft.EntityFrameworkCore;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

public sealed class LocationThresholdStoreTests : OrderingTestBase
{
    private LocationSetupStore _setups = null!;
    private LocationThresholdStore _store = null!;
    private int _customer;
    private int _rathdrum;
    private int _arklow;
    private int _large;
    private Guid _balm;
    private Guid _soap;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _setups = new LocationSetupStore(_db);
        _store = new LocationThresholdStore(_db, _setups);
        int town = await new GeographyStore(_db).AddTownAsync("Rathdrum");
        var customers = new CustomerStore(_db);
        _customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _rathdrum = (await customers.AddLocationAsync(_customer, "Murphy's Rathdrum", town)).Location!.Id;
        _arklow = (await customers.AddLocationAsync(_customer, "Murphy's Arklow", town)).Location!.Id;
        var catalog = new CatalogStore(_db, TimeProvider.System);
        _balm = (await catalog.TryAddAsync("LOW-1", "Balm", 1m)).Item!.Id;
        _soap = (await catalog.TryAddAsync("LOW-2", "Soap", 1m)).Item!.Id;

        // Both shops are large pharmacies, which are low on balm at 6.
        var profiles = new LocationProfileStore(_db);
        _large = (await profiles.AddAsync("Large pharmacy"))!.Id;
        await profiles.SetThresholdAsync(_large, _balm, 6m, UnitOfMeasure.Each, new LocationProfileImpact(0, 0));
        _db.LocationProfileLinks.AddRange(
            new LocationProfileLink { LocationId = _rathdrum, ProfileId = _large },
            new LocationProfileLink { LocationId = _arklow, ProfileId = _large });
        await _db.SaveChangesAsync();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    public async Task Should_BeatTheProfilesAtThatLocationOnly_When_ItHasItsOwn(int own)
    {
        await SetAsync(_balm, own, replaces: null);

        Assert.Equal([(_balm, own)], await AppliedAtAsync(_rathdrum));
        Assert.Equal([(_balm, 6m)], await AppliedAtAsync(_arklow));

        // Head Office still sees what the profiles ask for.
        ResolvedThreshold explained = (await _store.FindAsync(_customer, _rathdrum, _balm))!.Threshold;
        Assert.Equal(new OwnThreshold(own, UnitOfMeasure.Each), explained.Own);
        Assert.Equal(6m, explained.FromProfiles!.Value);
        Assert.Equal(["Large pharmacy"], explained.FromProfiles.From);
    }

    [Fact]
    public async Task Should_ApplyAndBeListed_When_NoProfileSetsOneForTheProduct()
    {
        Assert.Equal((null, null), Decides((await _store.FindAsync(_customer, _rathdrum, _soap))!.Threshold));
        await SetAsync(_soap, 4m, replaces: null);

        Assert.Equal([(_balm, 6m), (_soap, 4m)], await AppliedAtAsync(_rathdrum));
        Assert.Equal(
            [("Balm", (6m, null)), ("Soap", (null, 4m))],
            (await ListedAsync()).Select(threshold => (threshold.Product.Name, Decides(threshold))));
    }

    [Fact]
    public async Task Should_FollowTheProfilesAgain_When_ItIsRemoved()
    {
        await SetAsync(_balm, 2m, replaces: null);
        await SetAsync(_balm, null, replaces: 2m);

        Assert.Equal([(_balm, 6m)], await AppliedAtAsync(_rathdrum));
        Assert.Empty(await _db.LocationThresholds.ToListAsync());
    }

    [Fact]
    public async Task Should_SaveNothing_When_SomeoneElseChangedIt()
    {
        await SetAsync(_balm, 2m, replaces: null);

        foreach (decimal? stale in new decimal?[] { null, 3m })
        {
            Assert.Equal(SetLocationThresholdStatus.ThresholdChanged, await TrySetAsync(_balm, 9m, stale));
            Assert.Equal(SetLocationThresholdStatus.ThresholdChanged, await TrySetAsync(_balm, null, stale));

            // What is there already can be saved whatever the caller saw.
            Assert.Equal(SetLocationThresholdStatus.Saved, await TrySetAsync(_balm, 2m, stale));
        }

        Assert.Equal([(_balm, 2m)], await AppliedAtAsync(_rathdrum));
        await SetAsync(_balm, 9m, replaces: 2m);
        Assert.Equal([(_balm, 9m)], await AppliedAtAsync(_rathdrum));
    }

    [Fact]
    public async Task Should_LeaveItToTheProfiles_When_TheProductChangedUnit()
    {
        await SetAsync(_balm, 2m, replaces: null);
        await SetAsync(_soap, 4m, replaces: null);
        await _db.CatalogItems.Where(item => item.Id == _balm || item.Id == _soap)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, UnitOfMeasure.Kilogram));
        await new LocationProfileStore(_db).SetThresholdAsync(
            _large, _balm, 1.5m, UnitOfMeasure.Kilogram, new LocationProfileImpact(2, 2));

        // Two pieces say nothing about kilograms.
        Assert.Equal([(_balm, 1.5m)], await AppliedAtAsync(_rathdrum));

        // Both stay on the list, so that Head Office can set them again.
        Assert.Equal([(1.5m, 2m), (null, 4m)], (await ListedAsync()).Select(Decides));
        Assert.Equal(SetLocationThresholdStatus.UnitChanged, await TrySetAsync(_balm, 3m, 2m));
        Assert.Equal(SetLocationThresholdStatus.Saved, await _store.SetAsync(
            _customer, _rathdrum, _balm, 0.5m, UnitOfMeasure.Kilogram, new OwnThreshold(2m, UnitOfMeasure.Each)));
        Assert.Equal([(_balm, 0.5m)], await AppliedAtAsync(_rathdrum));

        // One that is out of use can still be taken away.
        await SetAsync(_soap, null, replaces: 4m);
        Assert.Equal([(1.5m, 0.5m)], (await ListedAsync()).Select(Decides));
    }

    [Fact]
    public async Task Should_FindAndSaveNothing_When_TheLocationOrProductIsUnknown()
    {
        var customers = new CustomerStore(_db);
        int other = (await customers.AddAsync("Hickey's"))!.Id;
        int town = await _db.Towns.Select(t => t.Id).SingleAsync();
        int prospect = (await customers.AddAsync("New chemist"))!.Id;
        int visited = (await customers.AddLocationAsync(prospect, "New chemist", town)).Location!.Id;
        await _db.Customers.Where(c => c.Id == prospect)
            .ExecuteUpdateAsync(c => c.SetProperty(row => row.IsProspect, true));

        // Head Office does not see a Prospect among the customers.
        foreach ((int customer, int location, Guid product) in new[]
                 {
                     (other, _rathdrum, _balm), (_customer, 999, _balm), (_customer, _rathdrum, Guid.NewGuid()),
                     (prospect, visited, _balm)
                 })
        {
            Assert.Null(await _store.FindAsync(customer, location, product));
            Assert.Equal(
                SetLocationThresholdStatus.NotFound,
                await _store.SetAsync(customer, location, product, 1m, UnitOfMeasure.Each, null));
        }

        Assert.Empty(await _db.LocationThresholds.ToListAsync());
    }

    [Fact]
    public async Task Should_NotCountTheLocationAsAffected_When_AProfileChangesTheSameThreshold()
    {
        await SetAsync(_balm, 2m, replaces: null);
        await SetAsync(_soap, 4m, replaces: null);
        var profiles = new LocationProfileStore(_db);

        Assert.Equal(new LocationProfileImpact(2, 1), await profiles.PreviewThresholdAsync(_large, _balm, 8m));
        Assert.Equal(new LocationProfileImpact(2, 1), await profiles.PreviewThresholdAsync(_large, _balm, null));

        // One in pieces does not hold off a threshold in kilograms.
        await _db.CatalogItems.Where(item => item.Id == _soap)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, UnitOfMeasure.Kilogram));
        Assert.Equal(new LocationProfileImpact(2, 2), await profiles.PreviewThresholdAsync(_large, _soap, 1.5m));
    }

    private static (decimal? FromProfiles, decimal? Own) Decides(ResolvedThreshold threshold) =>
        (threshold.FromProfiles?.Value, threshold.Own?.Threshold);

    /// <summary>What a rep's count at a location is compared with, by product code.</summary>
    private async Task<(Guid Product, decimal Threshold)[]> AppliedAtAsync(int location) =>
    [
        .. (await _setups.ReadThresholdsAsync(location, [_balm, _soap]))
            .OrderBy(applied => applied.ProductId == _soap)
            .Select(applied => (applied.ProductId, applied.Threshold))
    ];

    private async Task<IReadOnlyList<ResolvedThreshold>> ListedAsync() =>
        (await _setups.FindOverviewAsync(_customer, _rathdrum, null))!.Thresholds;

    private async Task SetAsync(Guid product, decimal? threshold, decimal? replaces) =>
        Assert.Equal(SetLocationThresholdStatus.Saved, await TrySetAsync(product, threshold, replaces));

    private Task<SetLocationThresholdStatus> TrySetAsync(Guid product, decimal? threshold, decimal? replaces) =>
        _store.SetAsync(
            _customer,
            _rathdrum,
            product,
            threshold,
            UnitOfMeasure.Each,
            replaces is { } seen ? new OwnThreshold(seen, UnitOfMeasure.Each) : null);
}

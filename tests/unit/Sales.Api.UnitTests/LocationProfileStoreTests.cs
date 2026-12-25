using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

public sealed class LocationProfileStoreTests : IAsyncLifetime
{
    private static readonly LocationProfileImpact Nobody = new(0, 0);

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private LocationProfileStore _store = null!;
    private int _large;
    private int _rural;
    private Guid _product;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _store = new LocationProfileStore(_db);
        _large = (await _store.AddAsync("Large pharmacy"))!.Id;
        _rural = (await _store.AddAsync("Rural"))!.Id;
        _product = await _db.CatalogItems.OrderBy(item => item.Sku).Select(item => item.Id).FirstAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Theory]
    [InlineData(2, 4, 2)]
    [InlineData(4, 2, 2)]
    [InlineData(null, 4, 4)]
    [InlineData(2, null, 2)]
    [InlineData(null, null, null)]
    public void Should_VisitMostOften_When_ProfilesDiffer(int? one, int? other, int? expected) =>
        Assert.Equal(expected, MostDemanding.VisitEveryWeeks(one, other));

    [Fact]
    public void Should_TakeLongestVisitAndHighestThreshold_When_ProfilesDiffer()
    {
        Assert.Equal(45, MostDemanding.VisitMinutes(30, 45));
        Assert.Equal(30, MostDemanding.VisitMinutes(30, null));
        Assert.Equal(6m, MostDemanding.Threshold(6m, 3m));
        Assert.Equal(3m, MostDemanding.Threshold(null, 3m));
    }

    [Fact]
    public async Task Should_KeepNamesUnique_When_CaseDiffers()
    {
        Assert.Null(await _store.AddAsync("LARGE PHARMACY"));
        Assert.Equal(ChangeLocationProfileStatus.DuplicateName, await _store.RenameAsync(_rural, "large pharmacy"));
        Assert.Equal(ChangeLocationProfileStatus.Saved, await _store.RenameAsync(_large, "Large Pharmacy"));
        Assert.Equal(ChangeLocationProfileStatus.NotFound, await _store.RenameAsync(999, "Other"));

        Assert.Equal(["Large Pharmacy", "Rural"], (await _store.ListAsync()).Select(profile => profile.Name));
    }

    [Fact]
    public async Task Should_CountOnlyLocationsWhoseDefaultChanges_When_AnotherProfileIsMoreDemanding()
    {
        await AddLocationsAsync([_large], [_large], [_large, _rural], [_rural]);
        await SetVisitsAsync(_rural, 2, 45);

        // The shop that is also Rural is visited every 2 weeks for 45 minutes already.
        Assert.Equal(new LocationProfileImpact(3, 2), await _store.PreviewVisitsAsync(_large, 4, 30));
        // Only the length changes there.
        Assert.Equal(new LocationProfileImpact(3, 3), await _store.PreviewVisitsAsync(_large, 4, 60));
        Assert.Equal(new LocationProfileImpact(3, 0), await _store.PreviewVisitsAsync(_large, null, null));
        Assert.Null(await _store.PreviewVisitsAsync(999, 4, 30));
    }

    [Fact]
    public async Task Should_SaveNothing_When_TheImpactIsNotTheExpectedOne()
    {
        Assert.Equal(ChangeLocationProfileStatus.Saved, await _store.SetVisitsAsync(_large, 4, 30, Nobody));
        await AddLocationsAsync([_large]);

        Assert.Equal(ChangeLocationProfileStatus.ImpactChanged, await _store.SetVisitsAsync(_large, 2, 30, Nobody));
        LocationProfileSummary kept = (await _store.FindAsync(_large, null))!.Profile;
        Assert.Equal((4, 30, 1), (kept.VisitEveryWeeks, kept.VisitMinutes, kept.LocationCount));

        // Saving what is there already changes nothing, so it needs no answer.
        Assert.Equal(ChangeLocationProfileStatus.Saved, await _store.SetVisitsAsync(_large, 4, 30, Nobody));
        Assert.Equal(
            ChangeLocationProfileStatus.Saved,
            await _store.SetVisitsAsync(_large, null, 30, new LocationProfileImpact(1, 1)));
        Assert.Null((await _store.FindAsync(_large, null))!.Profile.VisitEveryWeeks);
    }

    [Fact]
    public async Task Should_SetChangeAndRemoveThreshold_When_ImpactIsExpected()
    {
        await AddLocationsAsync([_large], [_large, _rural]);
        await SetThresholdAsync(_rural, 6m);

        Assert.Equal(new LocationProfileImpact(2, 1), await _store.PreviewThresholdAsync(_large, _product, 3m));
        Assert.Equal(new LocationProfileImpact(2, 2), await _store.PreviewThresholdAsync(_large, _product, 8m));
        Assert.Equal(
            ChangeLocationProfileStatus.ImpactChanged,
            await _store.SetThresholdAsync(_large, _product, 8m, UnitOfMeasure.Each, Nobody));
        await SetThresholdAsync(_large, 8m);
        ProductThreshold saved = Assert.Single((await _store.FindAsync(_large, null))!.Thresholds);
        Assert.Equal((_product, 8m, UnitOfMeasure.Each), (saved.Product.Id, saved.Threshold, saved.Unit));

        // The shop that is also Rural falls back to 6, and the other to none.
        Assert.Equal(new LocationProfileImpact(2, 2), await _store.PreviewThresholdAsync(_large, _product, null));
        await SetThresholdAsync(_large, null);
        Assert.Empty((await _store.FindAsync(_large, null))!.Thresholds);
        Assert.Null((await _store.FindThresholdAsync(_large, _product))!.Threshold.Threshold);
        Assert.Equal(6m, (await _store.FindThresholdAsync(_rural, _product))!.Threshold.Threshold);
    }

    [Fact]
    public async Task Should_IgnoreThresholdsInAnotherUnit_When_TheProductChangedUnit()
    {
        await AddLocationsAsync([_large, _rural]);
        await SetThresholdAsync(_large, 6m);
        await SetThresholdAsync(_rural, 6m);
        await _db.CatalogItems.Where(item => item.Id == _product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, UnitOfMeasure.Kilogram));

        Assert.Equal(
            ChangeLocationProfileStatus.UnitChanged,
            await _store.SetThresholdAsync(_large, _product, 6m, UnitOfMeasure.Each, Nobody));
        // Neither old threshold applies, so taking one away affects nobody and a lower one in kilograms does.
        Assert.Equal(new LocationProfileImpact(1, 0), await _store.PreviewThresholdAsync(_large, _product, null));
        Assert.Equal(new LocationProfileImpact(1, 1), await _store.PreviewThresholdAsync(_large, _product, 2.5m));
        // The same number in the new unit is a change.
        Assert.Equal(
            ChangeLocationProfileStatus.Saved,
            await _store.SetThresholdAsync(
                _large, _product, 6m, UnitOfMeasure.Kilogram, new LocationProfileImpact(1, 1)));
        Assert.Equal(UnitOfMeasure.Kilogram, (await _store.FindThresholdAsync(_large, _product))!.Threshold.Unit);
    }

    [Fact]
    public async Task Should_FindNothing_When_ProfileOrProductIsUnknown()
    {
        Assert.Null(await _store.FindAsync(999, null));
        Assert.Null(await _store.FindThresholdAsync(999, _product));
        Assert.Null(await _store.FindThresholdAsync(_large, Guid.NewGuid()));
        Assert.Null(await _store.PreviewThresholdAsync(_large, Guid.NewGuid(), 1m));
        Assert.Equal(ChangeLocationProfileStatus.NotFound, await _store.SetVisitsAsync(999, 1, 30, Nobody));
        Assert.Equal(
            ChangeLocationProfileStatus.NotFound,
            await _store.SetThresholdAsync(_large, Guid.NewGuid(), 1m, UnitOfMeasure.Each, Nobody));
    }

    private async Task SetVisitsAsync(int profile, int? everyWeeks, int? minutes) =>
        Assert.Equal(ChangeLocationProfileStatus.Saved, await _store.SetVisitsAsync(
            profile, everyWeeks, minutes, (await _store.PreviewVisitsAsync(profile, everyWeeks, minutes))!));

    private async Task SetThresholdAsync(int profile, decimal? threshold) =>
        Assert.Equal(ChangeLocationProfileStatus.Saved, await _store.SetThresholdAsync(
            profile, _product, threshold, UnitOfMeasure.Each,
            (await _store.PreviewThresholdAsync(profile, _product, threshold))!));

    /// <summary>Adds one location for each list of profiles. CD-002 will let Head Office choose them.</summary>
    private async Task AddLocationsAsync(params int[][] profiles)
    {
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        for (int i = 0; i < profiles.Length; i++)
        {
            int location = (await customers.AddLocationAsync(customer, $"Shop {i}", town)).Location!.Id;
            _db.LocationProfileLinks.AddRange(profiles[i].Select(
                profile => new LocationProfileLink { LocationId = location, ProfileId = profile }));
        }

        await _db.SaveChangesAsync();
    }
}

using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

public sealed class LocationSetupStoreTests : IAsyncLifetime
{
    private static readonly LocationSetup Empty = new(null, [], null);

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private LocationSetupStore _store = null!;
    private int _town;
    private int _murphy;
    private int _rathdrum;
    private int _arklow;
    private int _large;
    private int _rural;
    private int _pharmacy;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _store = new LocationSetupStore(_db);
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        _town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        _murphy = (await new CustomerStore(_db).AddAsync("Murphy Group"))!.Id;
        _rathdrum = await AddLocationAsync(_murphy, "Murphy's Rathdrum");
        _arklow = await AddLocationAsync(_murphy, "Murphy's Arklow");
        var profiles = new LocationProfileStore(_db);
        _large = (await profiles.AddAsync("Large pharmacy"))!.Id;
        _rural = (await profiles.AddAsync("Rural"))!.Id;
        _pharmacy = (await new DirectoryTypeStore(_db).AddAsync(DirectoryTypeKind.Locations, "Pharmacy"))!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_KeepTypeNamesUniqueAndCountLocations_When_Listing()
    {
        var types = new DirectoryTypeStore(_db);
        Assert.Null(await types.AddAsync(DirectoryTypeKind.Locations, "PHARMACY"));
        await types.AddAsync(DirectoryTypeKind.Locations, "Department store");
        await SetAsync(_rathdrum, Empty with { TypeId = _pharmacy });

        Assert.Equal(
            [("Department store", 0), ("Pharmacy", 1)],
            (await types.ListAsync(DirectoryTypeKind.Locations)).Select(type => (type.Name, type.UseCount)));
    }

    [Fact]
    public async Task Should_ResolveEachDefaultOnItsOwn_When_ALocationHasSeveralProfiles()
    {
        Guid product = await FirstProductAsync();
        await SetDefaultsAsync(_large, 2, 30, product, 6m);
        await SetDefaultsAsync(_rural, 4, 45, product, 3m);
        await SetAsync(_rathdrum, new LocationSetup(_pharmacy, [_large, _rural], null));

        LocationOverview overview = await OverviewAsync(_rathdrum);

        Assert.Equal("Pharmacy", overview.Type);
        Assert.Equal(["Large pharmacy", "Rural"], overview.Profiles.Select(profile => profile.Name));
        AssertDefault(2, ["Large pharmacy"], overview.Visits.ProfileEveryWeeks);
        AssertDefault(45, ["Rural"], overview.Visits.ProfileMinutes);
        ResolvedThreshold threshold = Assert.Single(overview.Thresholds);
        Assert.Equal(product, threshold.Product.Id);
        AssertDefault(6m, ["Large pharmacy"], threshold.Threshold);
        Assert.Null(overview.Next);
    }

    [Fact]
    public async Task Should_NameEveryProfile_When_TheyAskForTheSame()
    {
        await SetDefaultsAsync(_large, 2, null);
        await SetDefaultsAsync(_rural, 2, null);
        await SetAsync(_rathdrum, Empty with { ProfileIds = [_rural, _large] });

        LocationOverview overview = await OverviewAsync(_rathdrum);

        AssertDefault(2, ["Large pharmacy", "Rural"], overview.Visits.ProfileEveryWeeks);
        Assert.Null(overview.Visits.ProfileMinutes);
        Assert.Empty(overview.Thresholds);
    }

    [Fact]
    public async Task Should_LeaveOutAThreshold_When_TheProductChangedUnit()
    {
        Guid product = await FirstProductAsync();
        await SetDefaultsAsync(_large, null, null, product, 6m);
        await SetAsync(_rathdrum, Empty with { ProfileIds = [_large] });
        await _db.CatalogItems.Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.Unit, UnitOfMeasure.Kilogram));

        Assert.Empty((await OverviewAsync(_rathdrum)).Thresholds);
    }

    [Fact]
    public async Task Should_ShowTheRest_When_ThereAreMoreThresholdsThanFitAPage()
    {
        const int limit = CursorPagination.DefaultPageLimit;
        var catalog = new CatalogStore(_db, TimeProvider.System);
        for (int i = 0; i <= limit; i++)
        {
            Guid product = (await catalog.TryAddAsync($"PAGE-{i:D3}", $"Product {i}", 1m)).Item!.Id;
            _db.LocationProfileThresholds.Add(
                new LocationProfileThreshold { ProfileId = _large, ProductId = product, Threshold = 1m });
        }

        await _db.SaveChangesAsync();
        await SetAsync(_rathdrum, Empty with { ProfileIds = [_large] });

        LocationOverview first = await OverviewAsync(_rathdrum);
        LocationOverview last = await OverviewAsync(_rathdrum, first.Next);

        Assert.Equal((limit, $"PAGE-{limit - 1:D3}"), (first.Thresholds.Count, first.Next));
        Assert.Equal($"PAGE-{limit:D3}", Assert.Single(last.Thresholds).Product.Sku);
        Assert.Null(last.Next);
    }

    [Fact]
    public async Task Should_ReplaceTheWholeSetup_When_ItIsStillTheOneSeen()
    {
        var first = new LocationSetup(_pharmacy, [_large], _arklow);
        await SetAsync(_rathdrum, first);
        var second = new LocationSetup(null, [_rural], null);

        Assert.Equal(
            SetLocationSetupStatus.SetupChanged, await _store.SetAsync(_murphy, _rathdrum, second, Empty));
        Assert.True(first.IsSameAs((await FindAsync(_rathdrum)).Saved));
        // Saving what is there already changes nothing, so it does not matter what was seen.
        Assert.Equal(SetLocationSetupStatus.Saved, await _store.SetAsync(_murphy, _rathdrum, first, Empty));

        Assert.Equal(SetLocationSetupStatus.Saved, await _store.SetAsync(_murphy, _rathdrum, second, first));
        Assert.True(second.IsSameAs((await FindAsync(_rathdrum)).Saved));
    }

    [Fact]
    public async Task Should_RefuseTheMasterLocation_When_ItIsOfAnotherCustomerOrTheLocationItself()
    {
        int byrne = (await new CustomerStore(_db).AddAsync("Byrne Group"))!.Id;
        int stranger = await AddLocationAsync(byrne, "Byrne's");

        foreach (int master in new[] { stranger, _rathdrum, 999 })
            Assert.Equal(
                SetLocationSetupStatus.MasterNotAllowed,
                await _store.SetAsync(_murphy, _rathdrum, Empty with { MasterLocationId = master }, Empty));

        Assert.Null((await FindAsync(_rathdrum)).Saved.MasterLocationId);
        Assert.Equal([_arklow], (await FindAsync(_rathdrum)).Masters.Select(location => location.Id));
    }

    [Fact]
    public async Task Should_KeepOneLevel_When_LinkingBranches()
    {
        int wicklow = await AddLocationAsync(_murphy, "Murphy's Wicklow");
        await SetAsync(_rathdrum, Empty with { MasterLocationId = _arklow });

        // Rathdrum is a branch, so it cannot be a master. Arklow has a branch, so it cannot be one.
        Assert.Equal(
            SetLocationSetupStatus.MasterIsBranch,
            await _store.SetAsync(_murphy, wicklow, Empty with { MasterLocationId = _rathdrum }, Empty));
        Assert.Equal(
            SetLocationSetupStatus.MasterIsBranch,
            await _store.SetAsync(_murphy, _arklow, Empty with { MasterLocationId = wicklow }, Empty));
        Assert.Equal([_arklow], (await FindAsync(wicklow)).Masters.Select(location => location.Id));
        LocationSetupChoices arklow = await FindAsync(_arklow);
        Assert.Empty(arklow.Masters);
        Assert.Equal(1, arklow.BranchCount);

        Assert.Equal(_arklow, (await OverviewAsync(_rathdrum)).MasterLocation?.Id);
        Assert.Equal([_rathdrum], (await OverviewAsync(_arklow)).Branches.Select(location => location.Id));
    }

    [Fact]
    public async Task Should_KeepAnArchivedTypeButOfferItNowhereElse_When_ALocationHasIt()
    {
        await SetAsync(_rathdrum, Empty with { TypeId = _pharmacy });
        await new DirectoryTypeStore(_db).SetArchivedAsync(DirectoryTypeKind.Locations, _pharmacy, true);

        Assert.Equal([new TypeChoice(_pharmacy, "Pharmacy", true)], (await FindAsync(_rathdrum)).Types);
        Assert.Empty((await FindAsync(_arklow)).Types);
        await SetAsync(_rathdrum, new LocationSetup(_pharmacy, [_large], null));
        Assert.Equal(
            SetLocationSetupStatus.TypeNotAvailable,
            await _store.SetAsync(_murphy, _arklow, Empty with { TypeId = _pharmacy }, Empty));
    }

    [Fact]
    public async Task Should_SaveNothing_When_AnIdIsUnknown()
    {
        Assert.Equal(
            SetLocationSetupStatus.TypeNotAvailable,
            await _store.SetAsync(_murphy, _rathdrum, Empty with { TypeId = 999 }, Empty));
        Assert.Equal(
            SetLocationSetupStatus.UnknownProfile,
            await _store.SetAsync(_murphy, _rathdrum, new LocationSetup(_pharmacy, [_large, 999], null), Empty));
        Assert.Equal(SetLocationSetupStatus.LocationNotFound, await _store.SetAsync(999, _rathdrum, Empty, Empty));

        Assert.True(Empty.IsSameAs((await FindAsync(_rathdrum)).Saved));
        Assert.Null(await _store.FindAsync(999, _rathdrum));
        Assert.Null(await _store.FindOverviewAsync(999, _rathdrum, null));
    }

    private static void AssertDefault<T>(T value, string[] from, ResolvedDefault<T>? resolved) where T : struct
    {
        Assert.NotNull(resolved);
        Assert.Equal(value, resolved.Value);
        Assert.Equal(from, resolved.From);
    }

    private Task<Guid> FirstProductAsync() =>
        _db.CatalogItems.OrderBy(item => item.Sku).Select(item => item.Id).FirstAsync();

    private async Task<LocationSetupChoices> FindAsync(int location) => (await _store.FindAsync(_murphy, location))!;

    private async Task<LocationOverview> OverviewAsync(int location, string? after = null) =>
        (await _store.FindOverviewAsync(_murphy, location, after))!;

    private async Task SetAsync(int location, LocationSetup setup) =>
        Assert.Equal(
            SetLocationSetupStatus.Saved,
            await _store.SetAsync(_murphy, location, setup, (await FindAsync(location)).Saved));

    private async Task SetDefaultsAsync(
        int profile, int? everyWeeks, int? minutes, Guid? product = null, decimal? threshold = null)
    {
        var nobody = new LocationProfileImpact(0, 0);
        var profiles = new LocationProfileStore(_db);
        await profiles.SetVisitsAsync(profile, everyWeeks, minutes, nobody);
        if (product is { } id)
            await profiles.SetThresholdAsync(profile, id, threshold, UnitOfMeasure.Each, nobody);
    }

    private async Task<int> AddLocationAsync(int customer, string name) =>
        (await new CustomerStore(_db).AddLocationAsync(customer, name, _town)).Location!.Id;
}

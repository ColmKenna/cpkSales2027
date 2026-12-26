using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

public sealed class GeographyStoreTests : IAsyncLifetime
{
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private GeographyStore _store = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _store = new GeographyStore(_db);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ListEachLevelWithItsParents_When_PlacesAreNested()
    {
        Place region = await AddAsync("Leinster");
        Place county = await AddAsync("Wicklow", region.Id);
        Place town = await AddAsync("Rathdrum", region.Id, county.Id);

        GeographyPage? regions = await _store.ListAsync(null, null, null);
        GeographyPage? counties = await _store.ListAsync(region.Id, null, null);
        GeographyPage? towns = await _store.ListAsync(region.Id, county.Id, null);

        Assert.Equal((null, null, region), (regions!.Region, regions.County, Assert.Single(regions.Items)));
        Assert.Equal((region, null, county), (counties!.Region, counties.County, Assert.Single(counties.Items)));
        Assert.Equal((region, county, town), (towns!.Region, towns.County, Assert.Single(towns.Items)));
        Assert.Null(towns.Next);
    }

    [Fact]
    public async Task Should_FindNoParents_When_CountyIsInAnotherRegion()
    {
        Place leinster = await AddAsync("Leinster");
        Place munster = await AddAsync("Munster");
        Place wicklow = await AddAsync("Wicklow", leinster.Id);

        Assert.Null(await _store.ListAsync(munster.Id, wicklow.Id, null));
        Assert.Null(await _store.ListAsync(munster.Id + 100, null, null));
        Assert.Equal(
            AddPlaceStatus.ParentNotFound,
            (await _store.AddAsync("Arklow", munster.Id, wicklow.Id)).Status);
        Assert.Equal(
            AddPlaceStatus.ParentNotFound,
            (await _store.AddAsync("Wicklow", munster.Id + 100, null)).Status);
    }

    [Fact]
    public async Task Should_RefuseSameNameOnlyWithinOneParent_When_CaseDiffers()
    {
        Place leinster = await AddAsync("Leinster");
        Place munster = await AddAsync("Munster");
        await AddAsync("Border", leinster.Id);

        AddPlaceResult duplicate = await _store.AddAsync("BORDER", leinster.Id, null);

        Assert.Equal(new AddPlaceResult(AddPlaceStatus.DuplicateName), duplicate);
        await AddAsync("Border", munster.Id);
    }

    [Fact]
    public async Task Should_ReportDuplicateAndKeepNoPendingInsert_When_AnotherRequestAddsTheNameFirst()
    {
        var race = new BeforeSaveInterceptor(async () =>
        {
            await using OrderingDbContext other = _database.CreateContext();
            await new GeographyStore(other).AddAsync("Leinster", null, null);
        });
        await using OrderingDbContext db = _database.CreateContext(race);

        AddPlaceResult result = await new GeographyStore(db).AddAsync("Leinster", null, null);

        Assert.Equal(AddPlaceStatus.DuplicateName, result.Status);
        Assert.False(db.ChangeTracker.HasChanges());
        Assert.Equal(1, await _db.Regions.CountAsync());
    }

    [Fact]
    public async Task Should_FindTownsInEveryCountyByStartOfName_When_CaseDiffers()
    {
        Place region = await AddAsync("Leinster");
        Place wicklow = await AddAsync("Wicklow", region.Id);
        Place kildare = await AddAsync("Kildare", region.Id);
        Place newtownWicklow = await AddAsync("Newtown", region.Id, wicklow.Id);
        Place newtownKildare = await AddAsync("Newtown", region.Id, kildare.Id);
        await AddAsync("Rathdrum", region.Id, wicklow.Id);

        TownMatches found = await _store.FindTownsAsync("newT");

        Assert.Equal(
            [
                new TownSummary(newtownKildare.Id, "Newtown", "Kildare", "Leinster"),
                new TownSummary(newtownWicklow.Id, "Newtown", "Wicklow", "Leinster")
            ],
            found.Items);
        Assert.False(found.HasMore);
        Assert.Empty((await _store.FindTownsAsync("town")).Items);
        Assert.Empty((await _store.FindTownsAsync("%")).Items);
    }

    [Fact]
    public async Task Should_SayThereAreMoreTowns_When_TheSearchMatchesMoreThanOnePage()
    {
        Place region = await AddAsync("Leinster");
        Place county = await AddAsync("Wicklow", region.Id);
        for (int i = 0; i <= CursorPagination.DefaultPageLimit; i++)
            await AddAsync($"Rath {i:D2}", region.Id, county.Id);

        TownMatches found = await _store.FindTownsAsync("Rath");

        Assert.Equal(CursorPagination.DefaultPageLimit, found.Items.Count);
        Assert.True(found.HasMore);
    }

    [Fact]
    public async Task Should_KeepLocationsButTakeNoNewOnes_When_TownIsArchived()
    {
        Place region = await AddAsync("Leinster");
        Place county = await AddAsync("Wicklow", region.Id);
        Place town = await AddAsync("Arklow", region.Id, county.Id);
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        LocationSummary shop = (await customers.AddLocationAsync(customer, "Shop", town.Id)).Location!;

        TownDetails archived = (await _store.SetTownArchivedAsync(town.Id, true))!;

        Assert.Equal((true, 1, false), (archived.IsArchived, archived.LocationCount, archived.CanDelete));
        Assert.Empty((await _store.FindTownsAsync("Arklow")).Items);
        Assert.Equal(
            AddLocationStatus.TownNotFound, (await customers.AddLocationAsync(customer, "Other", town.Id)).Status);
        Assert.Equal([shop], (await customers.FindAsync(customer, null))!.Locations);
        Assert.True(Assert.Single((await _store.ListAsync(region.Id, county.Id, null))!.Items).IsArchived);
        Assert.Equal(AddPlaceStatus.DuplicateName, (await _store.AddAsync("Arklow", region.Id, county.Id)).Status);

        Assert.False((await _store.SetTownArchivedAsync(town.Id, false))!.IsArchived);
        Assert.Equal(
            AddLocationStatus.Added, (await customers.AddLocationAsync(customer, "Other", town.Id)).Status);
        Assert.Null(await _store.SetTownArchivedAsync(town.Id + 100, true));
    }

    [Fact]
    public async Task Should_DeleteOnlyTowns_When_NothingDependsOnThem()
    {
        Place region = await AddAsync("Leinster");
        Place county = await AddAsync("Wicklow", region.Id);
        Place unused = await AddAsync("Arklow", region.Id, county.Id);
        Place used = await AddAsync("Rathdrum", region.Id, county.Id);
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        await customers.AddLocationAsync(customer, "Shop", used.Id);

        Assert.True((await _store.FindTownAsync(unused.Id))!.CanDelete);
        Assert.Equal(DeleteTownStatus.InUse, (await _store.DeleteTownAsync(used.Id)).Status);
        DeleteTownResult deleted = await _store.DeleteTownAsync(unused.Id);

        Assert.Equal((DeleteTownStatus.Deleted, "Arklow"), (deleted.Status, deleted.Town!.Town.Name));
        Assert.Equal(DeleteTownStatus.NotFound, (await _store.DeleteTownAsync(unused.Id)).Status);
        Assert.Equal([used], (await _store.ListAsync(region.Id, county.Id, null))!.Items);
    }

    [Fact]
    public async Task Should_KeepTheTown_When_ALocationIsAddedWhileItIsDeleted()
    {
        Place region = await AddAsync("Leinster");
        Place county = await AddAsync("Wicklow", region.Id);
        Place town = await AddAsync("Arklow", region.Id, county.Id);
        int customer = (await new CustomerStore(_db).AddAsync("Murphy Group"))!.Id;
        await using OrderingDbContext db = _database.CreateContext(new BeforeSaveInterceptor(async () =>
        {
            await using OrderingDbContext other = _database.CreateContext();
            await new CustomerStore(other).AddLocationAsync(customer, "Shop", town.Id);
        }));

        DeleteTownResult result = await new GeographyStore(db).DeleteTownAsync(town.Id);

        Assert.Equal(DeleteTownStatus.InUse, result.Status);
        Assert.Equal(1, (await _store.FindTownAsync(town.Id))!.LocationCount);
    }

    private async Task<Place> AddAsync(string name, int? regionId = null, int? countyId = null)
    {
        AddPlaceResult result = await _store.AddAsync(name, regionId, countyId);
        Assert.Equal(AddPlaceStatus.Added, result.Status);
        return result.Place!;
    }
}

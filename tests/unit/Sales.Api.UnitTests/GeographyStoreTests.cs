using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Sales.Api.Data;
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

    private async Task<Place> AddAsync(string name, int? regionId = null, int? countyId = null)
    {
        AddPlaceResult result = await _store.AddAsync(name, regionId, countyId);
        Assert.Equal(AddPlaceStatus.Added, result.Status);
        return result.Place!;
    }

    private sealed class BeforeSaveInterceptor(Func<Task> action) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await action();
            return result;
        }
    }
}

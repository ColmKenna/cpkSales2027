using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

public sealed class UnassignedLocationStoreTests : IAsyncLifetime
{
    private const string Fiona = "manager-fiona";
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private GeographyStore _geography = null!;
    private CoverageStore _coverage = null!;
    private ManagedAreaStore _areas = null!;
    private UnassignedLocationStore _store = null!;
    private int _leinster, _munster, _wicklow, _dublin, _cork, _rathdrum;
    private int _customer;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _geography = new GeographyStore(_db);
        _coverage = new CoverageStore(_db, _geography, new RepStore(_db), _clock);
        _areas = new ManagedAreaStore(_db);
        _store = new UnassignedLocationStore(_db, _coverage, _areas);
        _leinster = (await _geography.AddAsync("Leinster", null, null)).Place!.Id;
        _munster = (await _geography.AddAsync("Munster", null, null)).Place!.Id;
        _wicklow = (await _geography.AddAsync("Wicklow", _leinster, null)).Place!.Id;
        _dublin = (await _geography.AddAsync("Dublin", _leinster, null)).Place!.Id;
        _cork = (await _geography.AddAsync("Cork", _munster, null)).Place!.Id;
        _rathdrum = await AddTownAsync("Rathdrum", _leinster, _wicklow);
        _customer = (await new CustomerStore(_db).AddAsync("Murphy Group"))!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ListOnlyTheChosenArea_When_TheManagerHasOne()
    {
        await AddLocationAsync("Wicklow shop", _rathdrum);
        await AddLocationAsync("Dublin shop", await AddTownAsync("Swords", _leinster, _dublin));
        int cobh = await AddTownAsync("Cobh", _munster, _cork);
        await AddLocationAsync("Cork shop", cobh);

        UnassignedLocationPage page = await ListAsync();
        Assert.Empty(page.Area);
        Assert.Equal((3, 3), (page.InArea, page.Everywhere));
        Assert.Equal(["Cork shop", "Wicklow shop", "Dublin shop"], NamesOn(page));

        Assert.True(await _areas.SetAsync(Fiona, [new(CoverageLevel.County, _wicklow), new(CoverageLevel.Region, _munster)]));
        page = await ListAsync();
        Assert.Equal(["Munster", "Wicklow"], page.Area.Select(area => area.Name));
        Assert.Equal((2, 3), (page.InArea, page.Everywhere));
        Assert.Equal(["Cork shop", "Wicklow shop"], NamesOn(page));
        Assert.Equal(3, NamesOn(await ListAsync(everywhere: true)).Length);

        // The area belongs to one manager, and a town that moves out of it takes its locations along.
        Assert.Equal(3, NamesOn((await _store.ListAsync("someone-else", false, null))!).Length);
        await _areas.SetAsync(Fiona, [new(CoverageLevel.County, _wicklow)]);
        Assert.Equal(["Wicklow shop"], NamesOn(await ListAsync()));
        Assert.True(await _areas.SetAsync(Fiona, []));
        Assert.Equal(3, NamesOn(await ListAsync()).Length);
    }

    [Fact]
    public async Task Should_LeaveOutACounty_When_ItsRegionIsChosenToo()
    {
        PlaceKey region = new(CoverageLevel.Region, _leinster);
        Assert.True(await _areas.SetAsync(
            Fiona, [region, new(CoverageLevel.County, _wicklow), region, new(CoverageLevel.County, _cork)]));

        ManagedAreaChoices choices = await _areas.ReadChoicesAsync(Fiona);
        Assert.Equal(["Leinster", "Dublin", "Wicklow", "Munster", "Cork"], choices.Areas.Select(area => area.Name));
        Assert.Equal([region, new PlaceKey(CoverageLevel.County, _cork)], choices.Chosen.OrderBy(place => place.Level));
    }

    [Fact]
    public async Task Should_ChangeNothing_When_APlaceIsNotARegionOrCounty()
    {
        PlaceKey county = new(CoverageLevel.County, _wicklow);
        await _areas.SetAsync(Fiona, [county]);

        Assert.False(await _areas.SetAsync(Fiona, [new(CoverageLevel.Region, 9999)]));
        Assert.False(await _areas.SetAsync(Fiona, [new(CoverageLevel.County, 9999)]));
        Assert.False(await _areas.SetAsync(Fiona, [new(CoverageLevel.Town, _rathdrum)]));

        Assert.Equal([county], (await _areas.ReadChoicesAsync(Fiona)).Chosen);
    }

    [Fact]
    public async Task Should_GroupByTownAndCountWhatIsClosed_When_ALocationIsClosedForGood()
    {
        int other = await AddTownAsync("Rathdrum", _leinster, _dublin);
        await AddLocationAsync("Beta", _rathdrum);
        await AddLocationAsync("Gamma", other);
        await AddLocationAsync("Alpha", _rathdrum);
        await CloseAsync(await AddLocationAsync("Shut", _rathdrum));
        int owned = await AddLocationAsync("Owned", _rathdrum);
        await AssignAsync(new PlaceKey(CoverageLevel.Location, owned), 1);
        await CloseAsync(await AddLocationAsync("Shut too", await AddTownAsync("Arklow", _leinster, _wicklow)));

        UnassignedLocationPage page = await ListAsync();

        Assert.Equal(3, page.Everywhere);
        Assert.Equal([("Wicklow", 2, 1), ("Dublin", 1, 0)], page.Towns.Select(t => (t.Town.County, t.Count, t.Closed)));
        Assert.Equal(["Alpha", "Beta", "Gamma"], NamesOn(page));

        // Assigning the town takes everything in it that nobody owned, and leaves what has a rep of its own.
        await AssignAsync(new PlaceKey(CoverageLevel.Town, _rathdrum), page.Towns[0].Count + page.Towns[0].Closed);
        Assert.Equal(["Gamma"], NamesOn(await ListAsync()));
    }

    [Fact]
    public async Task Should_ContinueATownOnTheNextPage_When_TheLastOneShownIsAssignedSince()
    {
        const int limit = CursorPagination.DefaultPageLimit;
        int arklow = await AddTownAsync("Arklow", _leinster, _wicklow);
        await AddLocationAsync("Zeta", arklow);
        for (int i = 0; i < limit; i++)
            await AddLocationAsync($"Shop {i:000}", _rathdrum);

        UnassignedLocationPage first = await ListAsync();
        Assert.Equal(["Arklow", "Rathdrum"], first.Towns.Select(town => town.Town.Name));
        Assert.Equal((limit, limit - 1), (first.Towns[1].Count, first.Towns[1].Locations.Count));
        await AssignAsync(new PlaceKey(CoverageLevel.Location, first.Next!.Value), 1);

        UnassignedLocationPage second = (await _store.ListAsync(Fiona, false, first.Next))!;
        UnassignedTown rest = Assert.Single(second.Towns);
        Assert.Equal($"Shop {limit - 1:000}", Assert.Single(rest.Locations).Location.Name);
        Assert.Equal(limit - 1, rest.Count);
        Assert.Null(second.Next);
        Assert.Null(await _store.ListAsync(Fiona, false, int.MaxValue));
    }

    private static string[] NamesOn(UnassignedLocationPage page) =>
        [.. page.Towns.SelectMany(town => town.Locations).Select(item => item.Location.Name)];

    private async Task<UnassignedLocationPage> ListAsync(bool everywhere = false) =>
        (await _store.ListAsync(Fiona, everywhere, null))!;

    private async Task<int> AddTownAsync(string name, int region, int county) =>
        (await _geography.AddAsync(name, region, county)).Place!.Id;

    private async Task<int> AddLocationAsync(string name, int town) =>
        (await new CustomerStore(_db).AddLocationAsync(_customer, name, town)).Location!.Id;

    private async Task CloseAsync(int location)
    {
        _db.PermanentClosures.Add(new PermanentClosure
        {
            LocationId = location, ClosedById = "head-office", ClosedAtUtc = _clock.GetUtcNow()
        });
        await _db.SaveChangesAsync();
    }

    private async Task AssignAsync(PlaceKey place, int moving) =>
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            place, Colm, Fiona, [new ExpectedMove(null, moving)]));
}

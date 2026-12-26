using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class LocationGapStoreTests : IAsyncLifetime
{
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private LocationGapStore _store = null!;
    private int _region;
    private int _county;
    private int _town;
    private int _customer;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        _coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        _store = new LocationGapStore(_db, _coverage);
        _region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        _county = (await geography.AddAsync("Wicklow", _region, null)).Place!.Id;
        _town = (await geography.AddAsync("Rathdrum", _region, _county)).Place!.Id;
        _customer = (await new CustomerStore(_db).AddAsync("Murphy Group"))!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ListAnInactiveMainContact_When_NobodyReplacedThem()
    {
        var contacts = new ContactStore(_db);
        int flagged = await AddLocationAsync("Flagged"), fine = await AddLocationAsync("Fine");
        await AddLocationAsync("Without contacts");
        int mary = (await contacts.AddAsync(_customer, flagged, "Mary Walsh")).Contact!.Id;
        int john = (await contacts.AddAsync(_customer, flagged, "John Byrne")).Contact!.Id;
        await contacts.AddAsync(_customer, fine, "Ann Doyle");
        Assert.Empty(await ListAsync(LocationGap.InactiveMainContact));

        // Someone who is not the main contact leaves no gap.
        await contacts.SetActiveAsync(_customer, flagged, john, isActive: false);
        Assert.Empty(await ListAsync(LocationGap.InactiveMainContact));
        await contacts.SetActiveAsync(_customer, flagged, john, isActive: true);

        await contacts.SetActiveAsync(_customer, flagged, mary, isActive: false);
        LocationWithGap item = Assert.Single(
            (await _store.ListAsync(LocationGap.InactiveMainContact, null))!.Items);
        Assert.Equal(("Flagged", "Mary Walsh"), (item.Location.Name, item.InactiveMainContact));

        await contacts.ReplaceMainAsync(_customer, flagged, john, mary);
        Assert.Empty(await ListAsync(LocationGap.InactiveMainContact));
    }

    [Fact]
    public async Task Should_ListNoProfile_When_ALocationHasNone()
    {
        int with = await AddLocationAsync("With");
        await AddLocationAsync("Without");
        int profile = (await new LocationProfileStore(_db).AddAsync("Rural"))!.Id;
        await new LocationSetupStore(_db).SetAsync(
            _customer, with, new LocationSetup(null, [profile], null), new LocationSetup(null, [], null));

        Assert.Equal(["Without"], await ListAsync(LocationGap.NoProfile));
    }

    [Theory]
    [InlineData("Region")]
    [InlineData("County")]
    [InlineData("Town")]
    [InlineData("Location")]
    public async Task Should_LeaveNoRep_When_AnyLevelIsAssigned(string level)
    {
        int shop = await AddLocationAsync("Shop");
        Assert.Equal(["Shop"], await ListAsync(LocationGap.NoRep));

        // A rep of somewhere else changes nothing.
        var geography = new GeographyStore(_db);
        int munster = (await geography.AddAsync("Munster", null, null)).Place!.Id;
        await AssignAsync(new PlaceKey(CoverageLevel.Region, munster));
        Assert.Equal(["Shop"], await ListAsync(LocationGap.NoRep));

        CoverageLevel assigned = Enum.Parse<CoverageLevel>(level);
        await AssignAsync(new PlaceKey(assigned, assigned switch
        {
            CoverageLevel.Region => _region,
            CoverageLevel.County => _county,
            CoverageLevel.Town => _town,
            _ => shop
        }));

        Assert.Empty(await ListAsync(LocationGap.NoRep));
    }

    [Fact]
    public async Task Should_ListAPositionAgain_When_TheRepTakesTheOnlyOneBack()
    {
        int shop = await AddLocationAsync("Shop");
        await AssignAsync(new PlaceKey(CoverageLevel.Location, shop));
        var positions = new LocationPositionStore(_db, _coverage, _clock);
        Assert.Equal(["Shop"], await ListAsync(LocationGap.UnconfirmedPosition));

        await positions.CaptureAsync(shop, Colm.Id, new PositionReading(new GeoPosition(52.9, -6.2), 10), false);
        Assert.Empty(await ListAsync(LocationGap.UnconfirmedPosition));

        int taken = Assert.Single(await positions.ReadAsync(shop, Colm.Id)).Id;
        await positions.RevertAsync(shop, Colm.Id, taken);
        Assert.Equal(["Shop"], await ListAsync(LocationGap.UnconfirmedPosition));
    }

    [Fact]
    public async Task Should_ContinueAfterALocation_When_ItsGapWasFixedSince()
    {
        const int limit = CursorPagination.DefaultPageLimit;
        for (int i = 0; i < limit + 1; i++)
            await AddLocationAsync($"Shop {i:000}");

        LocationGapPage first = (await _store.ListAsync(LocationGap.NoRep, null))!;
        Assert.Equal(limit, first.Items.Count);
        Assert.Equal(limit + 1, first.Counts[LocationGap.NoRep]);
        await AssignAsync(new PlaceKey(CoverageLevel.Location, first.Next!.Value));

        LocationGapPage second = (await _store.ListAsync(LocationGap.NoRep, first.Next))!;
        Assert.Equal($"Shop {limit:000}", Assert.Single(second.Items).Location.Name);
        Assert.Null(second.Next);
        Assert.Equal(limit, second.Counts[LocationGap.NoRep]);
        Assert.Null(await _store.ListAsync(LocationGap.NoRep, int.MaxValue));
    }

    private async Task<string[]> ListAsync(LocationGap gap)
    {
        LocationGapPage page = (await _store.ListAsync(gap, null))!;
        Assert.Equal(page.Items.Count, page.Counts[gap]);
        return [.. page.Items.Select(item => item.Location.Name)];
    }

    private async Task<int> AddLocationAsync(string name) =>
        (await new CustomerStore(_db).AddLocationAsync(_customer, name, _town)).Location!.Id;

    private async Task AssignAsync(PlaceKey place)
    {
        AssignmentImpact impact = (await _coverage.PreviewAsync(place, Colm.Id))!;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            place, Colm, "manager", [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }
}

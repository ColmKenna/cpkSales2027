using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

public sealed class BatchStoreTests : IAsyncLifetime
{
    private static readonly StaffMember _colm = new("rep-colm", "Colm", null);
    private static readonly StaffMember _aoife = new("rep-aoife", "Aoife", null);
    private static readonly StaffMember _brian = new("rep-brian", "Brian", null);
    private static readonly LocationFilter _all = new(null, null, null, null, null);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private BatchStore _store = null!;
    private int _region;
    private int _wicklow;
    private int _kildare;
    private int _rathdrum;
    private int _arklow;
    private int _naas;
    private int _murphy;
    private int _murphyRathdrum;
    private int _murphyArklow;
    private int _byrneRathdrum;
    private int _murphyNaas;

    // Colm holds Leinster, Brian holds Naas, and Colm also has Byrne's in Rathdrum by itself.
    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        var customers = new CustomerStore(_db);
        _coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        _store = new BatchStore(_db, _coverage, new RepStore(_db), _clock);
        _region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        _wicklow = (await geography.AddAsync("Wicklow", _region, null)).Place!.Id;
        _kildare = (await geography.AddAsync("Kildare", _region, null)).Place!.Id;
        _rathdrum = (await geography.AddAsync("Rathdrum", _region, _wicklow)).Place!.Id;
        _arklow = (await geography.AddAsync("Arklow", _region, _wicklow)).Place!.Id;
        _naas = (await geography.AddAsync("Naas", _region, _kildare)).Place!.Id;
        _murphy = (await customers.AddAsync("Murphy Group"))!.Id;
        int byrne = (await customers.AddAsync("Byrne"))!.Id;
        _murphyRathdrum = (await customers.AddLocationAsync(_murphy, "Pharmacy", _rathdrum)).Location!.Id;
        _murphyArklow = (await customers.AddLocationAsync(_murphy, "Pharmacy", _arklow)).Location!.Id;
        _murphyNaas = (await customers.AddLocationAsync(_murphy, "Pharmacy", _naas)).Location!.Id;
        _byrneRathdrum = (await customers.AddLocationAsync(byrne, "Corner shop", _rathdrum)).Location!.Id;
        await AssignAsync(CoverageLevel.Region, _region, _colm);
        await AssignAsync(CoverageLevel.Town, _naas, _brian);
        await AssignAsync(CoverageLevel.Location, _byrneRathdrum, _colm);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ListOnlyWhatTheRepOwns_When_NothingIsFiltered()
    {
        ReassignableLocations found = await _store.FindLocationsAsync(_colm.Id, _all);

        Assert.Equal((3, 3), (found.Owned, found.Matching));
        Assert.Equal(
            [_byrneRathdrum, _murphyArklow, _murphyRathdrum], found.Locations.Select(item => item.Location.Id));
        OwnedCounty wicklow = Assert.Single(found.Counties);
        Assert.Equal((_wicklow, "Wicklow", "Leinster"), (wicklow.Id, wicklow.Name, wicklow.Region));
        Assert.Equal([new OwnedTown(_arklow, "Arklow", 1), new OwnedTown(_rathdrum, "Rathdrum", 2)], wicklow.Towns);
        Assert.Equal(0, (await _store.FindLocationsAsync(_aoife.Id, _all)).Owned);
    }

    [Fact]
    public async Task Should_KeepOnlyWhatMatchesEveryPart_When_Filtered()
    {
        var profile = new LocationProfile { Name = "Large", NormalizedName = "LARGE" };
        var type = new LocationType { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.AddRange(
            profile, type, new LocationProfileLink { LocationId = _murphyArklow, ProfileId = 0, Profile = profile });
        await _db.SaveChangesAsync();
        await _db.Locations.Where(l => l.CustomerId == _murphy)
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.TypeId, type.Id));

        await AssertFoundAsync(_all with { Search = "murphy rathdrum" }, _murphyRathdrum);
        await AssertFoundAsync(_all with { Search = "murphy naas" });
        await AssertFoundAsync(_all with { CountyId = _wicklow }, _byrneRathdrum, _murphyArklow, _murphyRathdrum);
        await AssertFoundAsync(_all with { CountyId = _kildare });
        await AssertFoundAsync(_all with { TownId = _rathdrum }, _byrneRathdrum, _murphyRathdrum);
        await AssertFoundAsync(_all with { ProfileId = profile.Id }, _murphyArklow);
        await AssertFoundAsync(_all with { TypeId = type.Id }, _murphyArklow, _murphyRathdrum);
        await AssertFoundAsync(_all with { TypeId = type.Id, TownId = _rathdrum }, _murphyRathdrum);

        ReassignableLocations found = await _store.FindLocationsAsync(_colm.Id, _all with { TownId = _arklow });
        Assert.Equal((3, 1), (found.Owned, found.Matching));
        Assert.Equal(new FilterChoice(profile.Id, "Large"), Assert.Single(found.Profiles));
        Assert.Equal(new FilterChoice(type.Id, "Pharmacy"), Assert.Single(found.Types));
    }

    [Fact]
    public async Task Should_AssignEachLocationDirectlyUnderTheBatch_When_Reassigned()
    {
        _clock.Advance(TimeSpan.FromDays(1));
        DateTimeOffset now = _clock.GetUtcNow();

        // The same location twice is still one.
        int id = (await ReassignAsync([_murphyRathdrum, _byrneRathdrum, _byrneRathdrum]))!.Value;

        Assert.Equal("Aoife via Pharmacy", await OwnerAsync(_murphyRathdrum));
        Assert.Equal("Aoife via Corner shop", await OwnerAsync(_byrneRathdrum));
        Assert.Equal("Colm via Leinster", await OwnerAsync(_murphyArklow));
        BatchDetails details = (await _store.FindAsync(id))!;
        Assert.Equal(new BatchSummary(id, "Paternity cover", "Colm", "Aoife", now, 2), details.Batch);
        Assert.Equal([_byrneRathdrum, _murphyRathdrum], details.Locations.Select(item => item.Location.Id));

        AssignmentBatch batch = await _db.AssignmentBatches.AsNoTracking().Include(b => b.Assignments).SingleAsync();
        Assert.Equal((_colm.Id, _aoife.Id, "manager"), (batch.FromRepId, batch.ToRepId, batch.CreatedById));
        Assert.All(batch.Assignments, a => Assert.Equal(
            (_aoife.Id, "manager", now, (DateTimeOffset?)null), (a.RepId, a.AssignedById, a.AssignedAtUtc, a.EndedAtUtc)));

        // Only the one with an assignment of its own had one to end, at the moment of the batch. Reversing needs that.
        TerritoryAssignment ended = await _db.TerritoryAssignments.AsNoTracking().SingleAsync(a => a.EndedAtUtc != null);
        Assert.Equal((_byrneRathdrum, _colm.Id, batch.CreatedAtUtc), (ended.LocationId, ended.RepId, ended.EndedAtUtc));
        Assert.Null(ended.BatchId);
    }

    [Fact]
    public async Task Should_NameTheBatchInTheHistory_When_ItAssignedTheLocation()
    {
        int id = (await ReassignAsync([_murphyRathdrum]))!.Value;

        LocationHistory history = (await _coverage.FindLocationCoverageAsync(_murphyRathdrum))!.History;

        AssignmentPeriod period = Assert.Single(history.Assignments, period => period.Batch is not null);
        Assert.Equal((new BatchLink(id, "Paternity cover"), _aoife.Id), (period.Batch, period.RepId));
        Assert.Equal(AssignmentEffect.OwnerNow, period.Effect);
    }

    [Fact]
    public async Task Should_KeepTheBatchAsItWas_When_ALocationIsReassignedSince()
    {
        int id = (await ReassignAsync([_murphyRathdrum, _murphyArklow]))!.Value;
        _clock.Advance(TimeSpan.FromDays(1));

        await AssignAsync(CoverageLevel.Location, _murphyArklow, _brian);

        Assert.Equal(2, (await _store.FindAsync(id))!.Locations.Count);
        TerritoryAssignment unchanged = await _db.TerritoryAssignments.AsNoTracking()
            .SingleAsync(a => a.BatchId == id && a.EndedAtUtc == null);
        Assert.Equal(_murphyRathdrum, unchanged.LocationId);
    }

    [Fact]
    public async Task Should_ChangeNothing_When_TheRepDoesNotOwnEveryLocation()
    {
        Assert.Null(await ReassignAsync([_murphyRathdrum, _murphyNaas]));
        Assert.Null(await ReassignAsync([_murphyRathdrum, 9999]));

        Assert.Equal("Colm via Leinster", await OwnerAsync(_murphyRathdrum));
        Assert.Empty(await _db.AssignmentBatches.ToListAsync());

        // Sending the same batch again does not make another.
        Assert.NotNull(await ReassignAsync([_murphyRathdrum]));
        Assert.Null(await ReassignAsync([_murphyRathdrum]));
        Assert.Single((await _store.ListAsync(null)).Items);
    }

    [Fact]
    public async Task Should_ListEveryBatchOnceLatestFirst_When_FollowingPages()
    {
        const int count = CursorPagination.DefaultPageLimit + 1;
        for (int i = 0; i < count; i++)
            Assert.NotNull(await _store.ReassignAsync(
                "Cover", (i % 2 == 0 ? _colm : _aoife).Id, i % 2 == 0 ? _aoife : _colm, [_murphyRathdrum], "manager"));

        BatchPage first = await _store.ListAsync(null);
        BatchPage last = await _store.ListAsync(first.Next);

        int[] ids = [.. first.Items.Concat(last.Items).Select(batch => batch.Id)];
        Assert.Equal((count, count - 1), (ids.Length, first.Items.Count));
        Assert.Equal(ids.OrderDescending().Distinct(), ids);
        Assert.Null(last.Next);
        Assert.Null(await _store.FindAsync(9999));
    }

    [Fact]
    public async Task Should_CountButNotList_When_MoreMatchThanABatchCanHold()
    {
        _db.Locations.AddRange(Enumerable.Range(0, BatchLimits.MaxLocations).Select(i => new Location
        {
            CustomerId = _murphy, TownId = _arklow, Name = $"Branch {i}", NormalizedName = $"BRANCH {i}"
        }));
        await _db.SaveChangesAsync();

        ReassignableLocations everything = await _store.FindLocationsAsync(_colm.Id, _all);
        ReassignableLocations branches = await _store.FindLocationsAsync(_colm.Id, _all with { Search = "branch" });

        Assert.Equal(BatchLimits.MaxLocations + 3, everything.Matching);
        Assert.Empty(everything.Locations);
        Assert.Equal(BatchLimits.MaxLocations, branches.Locations.Count);
    }

    private async Task AssertFoundAsync(LocationFilter filter, params int[] expected)
    {
        ReassignableLocations found = await _store.FindLocationsAsync(_colm.Id, filter);
        Assert.Equal(expected, found.Locations.Select(item => item.Location.Id));
        Assert.Equal(expected.Length, found.Matching);
    }

    private Task<int?> ReassignAsync(int[] locations) =>
        _store.ReassignAsync("Paternity cover", _colm.Id, _aoife, locations, "manager");

    private async Task AssignAsync(CoverageLevel level, int id, StaffMember rep)
    {
        var place = new PlaceKey(level, id);
        AssignmentImpact impact = (await _coverage.PreviewAsync(place, rep.Id))!;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            place, rep, "manager", [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }

    private async Task<string?> OwnerAsync(int location) =>
        (await _coverage.FindAsync(new PlaceKey(CoverageLevel.Location, location)))![^1].Owner is { } owner
            ? $"{owner.RepName} via {owner.ViaName}"
            : null;
}

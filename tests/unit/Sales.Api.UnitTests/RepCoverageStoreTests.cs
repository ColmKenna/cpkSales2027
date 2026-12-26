using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using static Sales.Api.Features.Coverage.CoverageChangeKind;

namespace Sales.Api.UnitTests;

public sealed class RepCoverageStoreTests : IAsyncLifetime
{
    private static readonly StaffMember _colm = new("rep-colm", "Colm", null);
    private static readonly StaffMember _aoife = new("rep-aoife", "Aoife", null);
    private static readonly StaffMember _brian = new("rep-brian", "Brian", null);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private GeographyStore _geography = null!;
    private CoverageStore _coverage = null!;
    private BatchStore _batches = null!;
    private SpecialistStore _specialists = null!;
    private RepCoverageStore _store = null!;
    private PlaceKey _leinster, _wicklow, _wexford, _rathdrum, _arklow;
    private int _customer;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var reps = new RepStore(_db);
        _geography = new GeographyStore(_db);
        _coverage = new CoverageStore(_db, _geography, reps, _clock);
        _batches = new BatchStore(_db, _coverage, reps, _clock);
        _specialists = new SpecialistStore(_db, reps, new RepProductStore(_db, _clock), _clock);
        _store = new RepCoverageStore(_db, _specialists);
        _leinster = new PlaceKey(CoverageLevel.Region, (await _geography.AddAsync("Leinster", null, null)).Place!.Id);
        _wicklow = await AddCountyAsync("Wicklow");
        _wexford = await AddCountyAsync("Wexford");
        _rathdrum = await AddTownAsync("Rathdrum", _wicklow);
        _arklow = await AddTownAsync("Arklow", _wicklow);
        _customer = (await new CustomerStore(_db).AddAsync("Murphy Group"))!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_CountWhatOthersOwnAsCarvedOut_When_PartsAreAssignedMoreSpecifically()
    {
        int[] rathdrum = await AddLocationsAsync(_rathdrum, 4);
        int[] arklow = await AddLocationsAsync(_arklow, 3);
        await AssignAsync(_wicklow, _colm);
        DateTimeOffset since = _clock.GetUtcNow().AddHours(-1);
        await AssignAsync(_rathdrum, _aoife);
        await AssignAsync(At(rathdrum[0]), _colm);
        await AssignAsync(At(arklow[0]), _brian);

        RepCoverage colm = await ReadAsync(_colm);

        // The shop in Rathdrum that is Colm's again is not carved out, and is listed by itself as well.
        Assert.Equal(3, colm.Owned);
        HeldTerritory wicklow = Assert.Single(colm.Territories);
        Assert.Equal((_wicklow, _leinster.Id, "Wicklow", "Leinster", since, 7), (
            wicklow.Place, wicklow.ParentId, wicklow.Name, wicklow.Within, wicklow.Since, wicklow.Locations));
        Assert.Equal([new(_aoife.Id, "Aoife", 3), new OwnedLocations(_brian.Id, "Brian", 1)], wicklow.CarvedOut);
        Assert.Equal(1, colm.Assigned);
        Assert.Equal(rathdrum[0], Assert.Single(colm.Locations).Location.Id);

        HeldTerritory town = Assert.Single((await ReadAsync(_aoife)).Territories);
        Assert.Equal((_wicklow.Id, "Wicklow, Leinster", 4, 1), (
            town.ParentId, town.Within, town.Locations, town.CarvedOut.Sum(part => part.Count)));
    }

    [Fact]
    public async Task Should_ShowWhatWasGainedAndLost_When_OthersAreAssignedInsideTheTerritory()
    {
        await AddLocationsAsync(_rathdrum, 2);
        int[] arklow = await AddLocationsAsync(_arklow, 3);
        await AssignAsync(_leinster, _brian);
        await AssignAsync(_wicklow, _colm);
        await AssignAsync(_rathdrum, _aoife);
        await AssignAsync(At(arklow[1]), _aoife);
        await AssignAsync(_wicklow, _brian);

        RepCoverage colm = await ReadAsync(_colm);

        Assert.Equal((0, 0), (colm.Owned, colm.Territories.Count));
        Assert.Equal(
            [
                "Lost 2 Brian: Wicklow",
                "Lost 1 Aoife: Arklow shop 1",
                "Lost 2 Aoife: Rathdrum",
                "Gained 5 Brian: Wicklow"
            ],
            colm.Changes.Select(Describe));
        Assert.Equal(
            ["Gained 2 Colm: Wicklow", "Lost 5 Colm: Wicklow", "Gained 5 nobody: Leinster"],
            (await ReadAsync(_brian)).Changes.Select(Describe));
    }

    [Fact]
    public async Task Should_ListTheAssignmentAnyway_When_NoLocationChangesOwner()
    {
        await AddLocationsAsync(_rathdrum, 1);
        await AssignAsync(_rathdrum, _aoife);
        await AssignAsync(_wicklow, _colm);
        await AssignAsync(_wicklow, _brian);

        Assert.Equal(["Ended 0 nobody: Wicklow", "Assigned 0 nobody: Wicklow"],
            (await ReadAsync(_colm)).Changes.Select(Describe));

        // What Brian gains later in the county does not change that the county itself gained him nothing.
        await AssignAsync(_rathdrum, _brian);
        Assert.Equal(["Gained 1 Aoife: Rathdrum", "Assigned 0 nobody: Wicklow"],
            (await ReadAsync(_brian)).Changes.Select(Describe));
    }

    [Fact]
    public async Task Should_NameTheBatchOnce_When_ItIsMadeAndReversed()
    {
        int[] shops = [.. await AddLocationsAsync(_rathdrum, 2), .. await AddLocationsAsync(_arklow, 1)];
        await AssignAsync(_wicklow, _colm);
        await AssignAsync(At(shops[0]), _colm);
        int batch = (await _batches.ReassignAsync("Paternity cover", _colm.Id, _aoife, shops, "manager"))!.Value;
        _clock.Advance(TimeSpan.FromDays(1));
        var reversals = new BatchReversalStore(_db, _batches, _clock);
        HashSet<string> repIds = [_colm.Id, _aoife.Id];
        string[] keys = [.. (await reversals.PreviewAsync(batch, repIds))!.Locations.Select(location => location.Key!)];
        Assert.NotNull(await reversals.ReverseAsync(batch, repIds, keys, "manager"));

        RepCoverage colm = await ReadAsync(_colm);

        Assert.Equal(
            [
                "Gained 3 Aoife: Paternity cover reversed",
                "Lost 3 Aoife: Paternity cover",
                "Assigned 0 nobody: Rathdrum shop 0",
                "Gained 3 nobody: Wicklow"
            ],
            colm.Changes.Select(Describe));
        Assert.Equal((3, 1), (colm.Owned, colm.Assigned));
        Assert.Equal(["Lost 3 Colm: Paternity cover reversed", "Gained 3 Colm: Paternity cover"],
            (await ReadAsync(_aoife)).Changes.Select(Describe));
    }

    [Fact]
    public async Task Should_GroupLocations_When_SeveralAreTransferredOneByOne()
    {
        int[] shops = await AddLocationsAsync(_rathdrum, 3);
        await AssignAsync(At(shops[0]), _colm);
        await AssignAsync(At(shops[1]), _colm);
        var transfers = new TransferStore(_db, _coverage, new RepStore(_db), _clock);
        Assert.Equal(TransferStatus.Transferred, await transfers.TransferAsync(
            _colm.Id, _aoife, [At(shops[0]), At(shops[1])], new AgreedTransfer(2, []), "manager"));

        Assert.Equal(
            ["Lost 2 Aoife: one by one", "Gained 1 nobody: Rathdrum shop 1", "Gained 1 nobody: Rathdrum shop 0"],
            (await ReadAsync(_colm)).Changes.Select(Describe));
    }

    [Fact]
    public async Task Should_GiveTheMoveAsTheReason_When_ATownGoesToAnotherRepsCounty()
    {
        await AddLocationsAsync(_arklow, 2);
        int kept = (await AddLocationsAsync(_arklow, 1, "Kept"))[0];
        await AssignAsync(_wicklow, _colm);
        await AssignAsync(_wexford, _brian);
        await AssignAsync(At(kept), _colm);
        var towns = new TownMoveStore(_db, _geography, _coverage, _clock);
        Assert.Equal(MoveTownStatus.Moved, await towns.MoveAsync(
            _arklow.Id, _wexford.Id, new AgreedTownMove(_wicklow.Id, 3, 2, _colm.Id, _brian.Id), "office"));

        // Colm's county no longer has the town, but his history keeps it.
        RepCoverage colm = await ReadAsync(_colm);
        Assert.Equal((1, 0), (colm.Owned, Assert.Single(colm.Territories).Locations));
        Assert.Equal(["Lost 2 Brian: Arklow", "Assigned 0 nobody: Kept shop 0", "Gained 3 nobody: Wicklow"],
            colm.Changes.Select(Describe));
        Assert.Equal(("Wicklow", "Wexford"), (colm.Changes[0].TownMove!.FromCounty, colm.Changes[0].TownMove!.ToCounty));

        // Brian's county gained nothing when he got it.
        Assert.Equal(["Gained 2 Colm: Arklow", "Assigned 0 nobody: Wexford"],
            (await ReadAsync(_brian)).Changes.Select(Describe));
    }

    [Fact]
    public async Task Should_ListCurrentScopesFirst_When_ASpecialistAssignmentHasEnded()
    {
        await AddLocationsAsync(_rathdrum, 2);
        await AddLocationsAsync(_arklow, 1);
        int ended = await AttachAsync(_wicklow, "Wicklow");
        await _specialists.EndAsync(ended, "manager");
        _clock.Advance(TimeSpan.FromDays(1));
        int current = await AttachAsync(_rathdrum, "Rathdrum");

        RepCoverage brian = await ReadAsync(_brian);

        Assert.Equal([(current, 2, false), (ended, 0, true)], brian.Specialists.Select(specialist => (
            specialist.Assignment.Id, specialist.Matching, specialist.Assignment.EndedAt.HasValue)));
        Assert.Equal((0, 0), (brian.Owned, brian.AllChanges));

        Task<int> AttachAsync(PlaceKey place, string name) => _specialists.AssignAsync(
            _brian, [new ScopeGroup(null, new ScopeArea(place.Level, place.Id, name, null), null, [])], "manager");
    }

    [Fact]
    public async Task Should_ListRepsAndFormerOnes_When_SomeoneHasLeft()
    {
        await AddLocationsAsync(_rathdrum, 2);
        await AddLocationsAsync(_arklow, 1);
        await AssignAsync(_leinster, _colm);
        await AssignAsync(_rathdrum, _aoife);

        IReadOnlyList<RepListItem> reps = await _store.ListAsync([_brian, _colm]);

        Assert.Equal([new(_aoife, false, 2), new(_brian, true, 0), new RepListItem(_colm, true, 1)], reps);
        Assert.Equal(_aoife, await _store.FindFormerAsync(_aoife.Id));
        Assert.Null(await _store.FindFormerAsync(_brian.Id));
    }

    [Fact]
    public async Task Should_LimitTheChanges_When_ThereAreMany()
    {
        await AddLocationsAsync(_rathdrum, 1);
        for (int i = 0; i <= RepCoverageStore.ChangeLimit / 2; i++)
        {
            await AssignAsync(_rathdrum, _colm);
            await AssignAsync(_rathdrum, _aoife);
        }

        RepCoverage latest = await ReadAsync(_colm), all = await _store.ReadAsync(_colm.Id, allChanges: true);

        Assert.Equal((RepCoverageStore.ChangeLimit, 52), (latest.Changes.Count, latest.AllChanges));
        Assert.Equal(52, all.Changes.Count);
        Assert.Equal(all.Changes.Take(RepCoverageStore.ChangeLimit), latest.Changes);
    }

    [Fact]
    public async Task Should_GroupLocationsWithoutEffect_When_TheyAreAssignedOneByOneAtOnce()
    {
        int[] shops = await AddLocationsAsync(_rathdrum, 2);
        await AssignAsync(_wicklow, _colm);
        foreach (int shop in shops)
            Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(At(shop), _colm, "manager", []));

        Assert.Equal(["Assigned 0 nobody: one by one", "Gained 2 nobody: Wicklow"],
            (await ReadAsync(_colm)).Changes.Select(Describe));
    }

    private static string Describe(CoverageChange change)
    {
        string reason = change.Batch is { } batch ? $"{batch.Name}{(change.IsReversal ? " reversed" : null)}"
            : change.Place ?? "one by one";
        return $"{change.Kind} {change.Locations} {change.Other ?? "nobody"}: {reason}";
    }

    private static PlaceKey At(int location) => new(CoverageLevel.Location, location);

    private Task<RepCoverage> ReadAsync(StaffMember rep) => _store.ReadAsync(rep.Id, allChanges: false);

    private async Task<PlaceKey> AddCountyAsync(string name) =>
        new(CoverageLevel.County, (await _geography.AddAsync(name, _leinster.Id, null)).Place!.Id);

    private async Task<PlaceKey> AddTownAsync(string name, PlaceKey county) =>
        new(CoverageLevel.Town, (await _geography.AddAsync(name, _leinster.Id, county.Id)).Place!.Id);

    private async Task<int[]> AddLocationsAsync(PlaceKey town, int count, string? name = null)
    {
        name ??= town == _rathdrum ? "Rathdrum" : "Arklow";
        List<int> ids = [];
        for (int i = 0; i < count; i++)
            ids.Add((await new CustomerStore(_db).AddLocationAsync(_customer, $"{name} shop {i}", town.Id)).Location!.Id);
        return [.. ids];
    }

    /// <summary>Assigns the place a day after whatever happened last.</summary>
    private async Task AssignAsync(PlaceKey place, StaffMember rep)
    {
        _clock.Advance(TimeSpan.FromDays(1));
        AssignmentImpact impact = (await _coverage.PreviewAsync(place, rep.Id))!;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            place, rep, "manager", [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
        _clock.Advance(TimeSpan.FromHours(1));
    }
}

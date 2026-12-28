using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.UnitTests;

public sealed class TownMoveStoreTests : IAsyncLifetime
{
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);
    private static readonly StaffMember Brian = new("rep-brian", "Brian", null);
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", null);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private GeographyStore _geography = null!;
    private CoverageStore _coverage = null!;
    private TownMoveStore _store = null!;
    private int _leinster;
    private int _customer;
    private PlaceKey _wicklow;
    private PlaceKey _wexford;
    private PlaceKey _arklow;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _geography = new GeographyStore(_db);
        _coverage = new CoverageStore(_db, _geography, new RepStore(_db), _clock);
        _store = new TownMoveStore(_db, _geography, _coverage, _clock);
        _leinster = (await _geography.AddAsync("Leinster", null, null)).Place!.Id;
        _wicklow = await AddCountyAsync("Wicklow");
        _wexford = await AddCountyAsync("Wexford");
        _arklow = new PlaceKey(
            CoverageLevel.Town, (await _geography.AddAsync("Arklow", _leinster, _wicklow.Id)).Place!.Id);
        _customer = (await new CustomerStore(_db).AddAsync("Murphy Group"))!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ShowTheNewRepThenMoveEveryLocation_When_TheCountiesHaveDifferentReps()
    {
        PlaceKey[] shops = await AddLocationsAsync(23);
        await AssignAsync(_wicklow, Colm);
        await AssignAsync(_wexford, Brian);

        TownMoveForm form = (await _store.PreviewAsync(_arklow.Id, _wexford.Id))!;

        Assert.Equal("Wexford", form.Destination!.Name);
        Assert.Equal([form.Destination], form.Counties);
        Assert.False(form.IsNameTaken);
        TownMoveImpact impact = form.Impact!;
        Assert.Equal((23, 23, "Colm", "Brian"), (impact.Locations, impact.Following, impact.From!.RepName, impact.To!.RepName));
        Assert.Empty(impact.Kept);
        Assert.Equal("Wicklow", (await _geography.FindTownAsync(_arklow.Id))!.Town.County);

        Assert.Equal(MoveTownStatus.Moved, await MoveAsync(form));

        Assert.Equal("Wexford", (await _geography.FindTownAsync(_arklow.Id))!.Town.County);
        Assert.Equal(23, await _coverage.OwnedBy(Brian.Id).CountAsync());
        Assert.Equal(0, await _coverage.OwnedBy(Colm.Id).CountAsync());
        Assert.Equal(RepOwnership.Current, await _coverage.ReadOwnershipAsync(shops[0].Id, Brian.Id));
        Api.Features.Directory.TownMove kept = await _db.TownMoves.AsNoTracking().SingleAsync();
        Assert.Equal((_wicklow.Id, "office", _clock.GetUtcNow()), (kept.FromCountyId, kept.MovedById, kept.MovedAtUtc));
    }

    [Fact]
    public async Task Should_LeaveMoreSpecificAssignmentsAlone_When_ALocationOrTheTownHasItsOwnRep()
    {
        PlaceKey[] shops = await AddLocationsAsync(3);
        await AssignAsync(_wicklow, Colm);
        await AssignAsync(shops[0], Aoife);

        TownMoveImpact partly = (await _store.PreviewAsync(_arklow.Id, _wexford.Id))!.Impact!;
        Assert.Equal((3, 2, false), (partly.Locations, partly.Following, partly.IsTownAssigned));
        Assert.Null(partly.To);
        Assert.Equal([new OwnedLocations(Aoife.Id, "Aoife", 1)], partly.Kept);

        await AssignAsync(_arklow, Brian);
        TownMoveImpact town = (await _store.PreviewAsync(_arklow.Id, _wexford.Id))!.Impact!;
        Assert.Equal((3, 0, true), (town.Locations, town.Following, town.IsTownAssigned));
        Assert.Equal(
            [new OwnedLocations(Brian.Id, "Brian", 2), new OwnedLocations(Aoife.Id, "Aoife", 1)], town.Kept);

        Assert.Equal(MoveTownStatus.Moved, await MoveAsync(_wexford));
        Assert.Equal(2, await _coverage.OwnedBy(Brian.Id).CountAsync());
        Assert.Equal(1, await _coverage.OwnedBy(Aoife.Id).CountAsync());
    }

    [Fact]
    public async Task Should_RememberWhoOwnedALocation_When_ItsTownHasMovedTwice()
    {
        PlaceKey shop = (await AddLocationsAsync(1))[0];
        await AssignAsync(_wicklow, Colm);
        await AssignAsync(_wexford, Brian);
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(RepOwnership.Never, await _coverage.ReadOwnershipAsync(shop.Id, Brian.Id));

        await MoveAsync(_wexford);
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(RepOwnership.Former, await _coverage.ReadOwnershipAsync(shop.Id, Colm.Id));
        Assert.Equal(RepOwnership.Current, await _coverage.ReadOwnershipAsync(shop.Id, Brian.Id));

        // Aoife gets Wicklow while the town is away, so only the move back makes it hers.
        await AssignAsync(_wicklow, Aoife);
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(RepOwnership.Never, await _coverage.ReadOwnershipAsync(shop.Id, Aoife.Id));
        await MoveAsync(_wicklow);
        Assert.Equal(RepOwnership.Current, await _coverage.ReadOwnershipAsync(shop.Id, Aoife.Id));
        Assert.Equal(RepOwnership.Former, await _coverage.ReadOwnershipAsync(shop.Id, Brian.Id));
        Assert.Equal(RepOwnership.Former, await _coverage.ReadOwnershipAsync(shop.Id, Colm.Id));
    }

    [Fact]
    public async Task Should_CountACountyOnlyWhileTheTownWasInIt_When_ReadingTheHistory()
    {
        DateTimeOffset start = _clock.GetUtcNow();
        PlaceKey shop = (await AddLocationsAsync(1))[0];
        await AssignAsync(new PlaceKey(CoverageLevel.Region, _leinster), Aoife);
        await AssignAsync(_wicklow, Colm);
        await AssignAsync(_wexford, Brian);
        _clock.Advance(TimeSpan.FromDays(1));
        await MoveAsync(_wexford);
        _clock.Advance(TimeSpan.FromDays(1));
        await AssignAsync(_wicklow, Aoife);
        _clock.Advance(TimeSpan.FromDays(1));
        await AssignAsync(_wicklow, Colm);
        _clock.Advance(TimeSpan.FromDays(1));
        await MoveAsync(_wicklow);

        LocationHistory history = (await _coverage.FindLocationCoverageAsync(shop.Id))!.History;

        // Aoife had Wicklow only while the town was away. Both counties are in Leinster, so her time there is whole.
        Assert.Equal(
            [
                ("Colm", "Wicklow", start.AddDays(4), null, AssignmentEffect.OwnerNow),
                ("Brian", "Wexford", start.AddDays(1), start.AddDays(4), AssignmentEffect.OwnerBefore),
                ("Colm", "Wicklow", start, start.AddDays(1), AssignmentEffect.OwnerBefore),
                ("Aoife", "Leinster", start, (DateTimeOffset?)null, AssignmentEffect.NeverOwner)
            ],
            history.Assignments.Select(period =>
                (period.RepName, period.Place, period.From, period.Until, period.Effect)));
        Assert.Equal(
            [
                new CountyChange("Wexford", "Wicklow", start.AddDays(4)),
                new CountyChange("Wicklow", "Wexford", start.AddDays(1))
            ],
            history.TownMoves);
    }

    [Fact]
    public async Task Should_RememberTheRegionsRep_When_TheTownMovesToAnotherRegion()
    {
        PlaceKey shop = (await AddLocationsAsync(1))[0];
        await AssignAsync(new PlaceKey(CoverageLevel.Region, _leinster), Colm);
        int munster = (await _geography.AddAsync("Munster", null, null)).Place!.Id;
        var cork = new PlaceKey(CoverageLevel.County, (await _geography.AddAsync("Cork", munster, null)).Place!.Id);
        _clock.Advance(TimeSpan.FromDays(1));

        Assert.Equal(MoveTownStatus.Moved, await MoveAsync(cork));

        Assert.Equal(RepOwnership.Former, await _coverage.ReadOwnershipAsync(shop.Id, Colm.Id));
        Assert.Equal(0, await _coverage.OwnedBy(Colm.Id).CountAsync());
    }

    [Fact]
    public async Task Should_MoveNothing_When_TheImpactIsNotTheOneAgreedTo()
    {
        await AddLocationsAsync(1);
        await AssignAsync(_wicklow, Colm);
        TownMoveForm form = (await _store.PreviewAsync(_arklow.Id, _wexford.Id))!;

        await AssignAsync(_wexford, Brian);
        Assert.Equal(MoveTownStatus.ImpactChanged, await MoveAsync(form));

        form = (await _store.PreviewAsync(_arklow.Id, _wexford.Id))!;
        await new CustomerStore(_db).AddLocationAsync(_customer, "Late", _arklow.Id);
        Assert.Equal(MoveTownStatus.ImpactChanged, await MoveAsync(form));

        Assert.Equal("Wicklow", (await _geography.FindTownAsync(_arklow.Id))!.Town.County);
        Assert.Equal(0, await _db.TownMoves.CountAsync());
    }

    [Fact]
    public async Task Should_RefuseTheMove_When_TheCountyHasATownWithTheSameName()
    {
        Place other = (await _geography.AddAsync("ARKLOW", _leinster, _wexford.Id)).Place!;
        await _geography.SetTownArchivedAsync(other.Id, true);

        TownMoveForm form = (await _store.PreviewAsync(_arklow.Id, _wexford.Id))!;

        Assert.True(form.IsNameTaken);
        Assert.Equal(MoveTownStatus.NameTaken, await MoveAsync(form));
    }

    [Fact]
    public async Task Should_ChangeNothing_When_ThePlacesAreMissingOrTheTownIsThereAlready()
    {
        Assert.Null(await _store.PreviewAsync(9999, null));
        Assert.Null(await _store.PreviewAsync(_arklow.Id, 9999));
        Assert.Null((await _store.PreviewAsync(_arklow.Id, _wicklow.Id))!.Destination);
        var nothing = new AgreedTownMove(_wicklow.Id, 0, 0, null, null);

        Assert.Equal(MoveTownStatus.NotFound, await _store.MoveAsync(9999, _wexford.Id, nothing, "office"));
        Assert.Equal(MoveTownStatus.NotFound, await _store.MoveAsync(_arklow.Id, 9999, nothing, "office"));
        Assert.Equal(MoveTownStatus.Moved, await _store.MoveAsync(_arklow.Id, _wicklow.Id, nothing, "office"));
        Assert.Equal(0, await _db.TownMoves.CountAsync());
    }

    [Fact]
    public async Task Should_KeepTheTown_When_ItIsInTheAssignmentHistoryOnly()
    {
        await MoveAsync(_wexford);
        Assert.True((await _geography.FindTownAsync(_arklow.Id))!.CanDelete);

        await AssignAsync(_arklow, Colm);

        Assert.Equal(DeleteTownStatus.InUse, (await _geography.DeleteTownAsync(_arklow.Id)).Status);
    }

    [Fact]
    public async Task Should_DeleteTheTown_When_ItHasOnlyMoved()
    {
        await MoveAsync(_wexford);

        Assert.Equal(DeleteTownStatus.Deleted, (await _geography.DeleteTownAsync(_arklow.Id)).Status);
        Assert.Equal(0, await _db.TownMoves.CountAsync());
    }

    private async Task<PlaceKey> AddCountyAsync(string name) =>
        new(CoverageLevel.County, (await _geography.AddAsync(name, _leinster, null)).Place!.Id);

    private async Task<PlaceKey[]> AddLocationsAsync(int count)
    {
        var customers = new CustomerStore(_db);
        List<PlaceKey> added = [];
        for (int i = 0; i < count; i++)
            added.Add(new PlaceKey(
                CoverageLevel.Location,
                (await customers.AddLocationAsync(_customer, $"Shop {i:D2}", _arklow.Id)).Location!.Id));
        return [.. added];
    }

    private async Task AssignAsync(PlaceKey place, StaffMember rep)
    {
        AssignmentImpact impact = (await _coverage.PreviewAsync(place, rep.Id))!;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            place, rep, "manager", [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }

    private async Task<MoveTownStatus> MoveAsync(PlaceKey county) =>
        await MoveAsync((await _store.PreviewAsync(_arklow.Id, county.Id))!);

    private Task<MoveTownStatus> MoveAsync(TownMoveForm form) => _store.MoveAsync(
        _arklow.Id,
        form.Destination!.Id,
        new AgreedTownMove(
            form.Details.CountyId,
            form.Impact!.Locations,
            form.Impact.Following,
            form.Impact.From?.RepId,
            form.Impact.To?.RepId),
        "office");
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

/// <summary>
///     Fiona looks after Leinster, where Aoife has a shop. Colm has one in Munster and is off from Monday 12 to
///     Wednesday 14 October. His visit is due by Friday 16, and Gerard decides who covers it.
/// </summary>
public sealed class TeamCoverStoreTests : IAsyncLifetime
{
    private const string Fiona = "manager-fiona";
    private const string Gerard = "manager-gerard";
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", null);
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);
    private static readonly StaffMember Brian = new("rep-brian", "Brian", null);

    // Thursday.
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 8, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private ManagedAreaStore _areas = null!;
    private AbsenceVisitStore _decisions = null!;
    private TeamCoverStore _store = null!;
    private int _leinster, _munster, _wicklowShop, _corkShop, _visit, _absence;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        var reps = new RepStore(_db);
        _coverage = new CoverageStore(_db, geography, reps, _clock);
        _areas = new ManagedAreaStore(_db);
        _decisions = new AbsenceVisitStore(_db, reps, _clock);
        _store = new TeamCoverStore(_db, _areas, new BusinessCalendar(_clock));
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        (_leinster, _wicklowShop) = await AddShopAsync("Leinster", "Wicklow", "Rathdrum", "Wicklow shop");
        (_munster, _corkShop) = await AddShopAsync("Munster", "Cork", "Cobh", "Cork shop");
        await AssignAsync(_wicklowShop, Aoife, null);
        await AssignAsync(_corkShop, Colm, null);
        await ChooseAreaAsync(_leinster);

        var due = new VisitDue
        {
            LocationId = _corkShop, StartsOn = Oct(5), EndsOn = Oct(16), State = VisitDueState.Open, ScheduledOn = Oct(13)
        };
        _db.VisitDues.Add(due);
        await _db.SaveChangesAsync();
        _visit = due.Id;
        var absences = new PlannedAbsenceStore(_db, reps, new RepWorkingDayStore(_db, reps), _decisions, _clock);
        Assert.Equal(1, (await absences.RecordAsync(Colm, DaysOff, null, Gerard)).VisitsOffTheirDay);
        _absence = await _db.PlannedAbsences.Select(absence => absence.Id).SingleAsync();

        async Task<(int Region, int Shop)> AddShopAsync(string region, string county, string town, string shop)
        {
            int regionId = (await geography.AddAsync(region, null, null)).Place!.Id;
            int countyId = (await geography.AddAsync(county, regionId, null)).Place!.Id;
            int townId = (await geography.AddAsync(town, regionId, countyId)).Place!.Id;
            return (regionId, (await customers.AddLocationAsync(customer, shop, townId)).Location!.Id);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_TellTheManager_When_AnotherOneAsksTheirRepToCover()
    {
        Assert.Empty((await _store.ReadAsync(Fiona)).Covers);
        await CoverAsync(Aoife, Gerard);

        TeamCovers read = await _store.ReadAsync(Fiona);
        TeamCover cover = Assert.Single(read.Covers);
        Assert.False(read.NeedsArea);
        Assert.Equal((_absence, "Aoife", "Colm"), (cover.AbsenceId, cover.RepName, cover.AbsentRepName));
        Assert.Equal(
            new TeamCoverVisit(_corkShop, "Cork shop", "Cobh", "Cork", Oct(16)), Assert.Single(cover.Visits));

        // Gerard decided it, so it is no news to him, whatever area he looks after.
        await ChooseAreaAsync(_leinster, Gerard);
        Assert.Empty((await _store.ReadAsync(Gerard)).Covers);
    }

    [Fact]
    public async Task Should_SayNothing_When_ItIsNotTheirRepOrNotAnotherTeam()
    {
        // Brian has no location in Leinster.
        await CoverAsync(Brian, Gerard);
        Assert.Empty((await _store.ReadAsync(Fiona)).Covers);

        // Fiona's own decision.
        await CoverAsync(Aoife, Fiona);
        Assert.Empty((await _store.ReadAsync(Fiona)).Covers);

        // Both reps are hers.
        await CoverAsync(Aoife, Gerard);
        await ChooseAreasAsync(Fiona, _leinster, _munster);
        Assert.Empty((await _store.ReadAsync(Fiona)).Covers);
    }

    [Fact]
    public async Task Should_StopTelling_When_TheVisitIsMadeOrTheCoverEnds()
    {
        await CoverAsync(Aoife, Gerard);
        await SetStateAsync(VisitDueState.Done);
        Assert.Empty((await _store.ReadAsync(Fiona)).Covers);

        // Friday is the last day.
        await SetStateAsync(VisitDueState.Open);
        _clock.Advance(TimeSpan.FromDays(8));
        Assert.Single((await _store.ReadAsync(Fiona)).Covers);
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Empty((await _store.ReadAsync(Fiona)).Covers);

        Task<int> SetStateAsync(VisitDueState state) =>
            _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.State, state));
    }

    [Fact]
    public async Task Should_AskForAnArea_When_ThereAreCoversAndTheManagerHasNone()
    {
        await _areas.SetAsync(Fiona, []);
        Assert.False((await _store.ReadAsync(Fiona)).NeedsArea);
        await CoverAsync(Aoife, Gerard);

        TeamCovers read = await _store.ReadAsync(Fiona);
        Assert.True(read.NeedsArea);
        Assert.Empty(read.Covers);
        Assert.False((await _store.ReadAsync(Gerard)).NeedsArea);
    }

    [Fact]
    public async Task Should_LeaveOutAVisitInTheirOwnArea_When_ItWasLeftWithARepWhoOwnsNothingThere()
    {
        // The visit stays with Colm while his shop goes to Brian.
        await _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.LeftWithId, Colm.Id));
        await AssignAsync(_corkShop, Brian, Colm.Id);
        await CoverAsync(Aoife, Gerard);
        Assert.Single((await _store.ReadAsync(Fiona)).Covers);

        await ChooseAreasAsync(Fiona, _leinster, _munster);
        Assert.Empty((await _store.ReadAsync(Fiona)).Covers);
    }

    private static AbsentDays DaysOff => new(Oct(12), Oct(14), null);

    private static DateOnly Oct(int day) => new(2026, 10, day);

    private Task ChooseAreaAsync(int region, string managerId = Fiona) => ChooseAreasAsync(managerId, region);

    private async Task ChooseAreasAsync(string managerId, params int[] regions) => Assert.True(await _areas.SetAsync(
        managerId, [.. regions.Select(region => new PlaceKey(CoverageLevel.Region, region))]));

    private async Task CoverAsync(StaffMember rep, string managerId) => Assert.Equal(
        new DecideVisitsResult(DecideVisitsStatus.Decided, 1),
        await _decisions.DecideAsync(
            _absence, DaysOff, [_visit], new VisitDecision(AbsenceDecision.Cover, CoveringRep: rep), false, managerId));

    private async Task AssignAsync(int shop, StaffMember rep, string? from) => Assert.Equal(
        AssignStatus.Assigned,
        await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, shop), rep, Gerard, [new ExpectedMove(from, 1)]));
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

/// <summary>
///     Colm holds Wicklow with two shops in Rathdrum. Each has an open visit that is due by Friday 16 October, and Colm
///     means to make both on Tuesday 13.
/// </summary>
public sealed class VisitHandoverTests : OrderingTestBase
{
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", null);
    private static readonly StaffMember Brian = new("rep-brian", "Brian", null);

    // Thursday.
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 8, 9, 0, 0, TimeSpan.Zero));
    private CoverageStore _coverage = null!;
    private BatchStore _batches = null!;
    private AbsenceVisitStore _decisions = null!;
    private PlannedAbsenceStore _absences = null!;
    private VisitScheduleStore _schedule = null!;
    private PlannerStore _planner = null!;
    private RepHomeStore _home = null!;
    private RepLocationStore _locations = null!;
    private CallStore _calls = null!;
    private CycleEndStore _digest = null!;
    private int _wicklow;
    private int _kildare;
    private int _town;
    private int _murphys;
    private int _byrnes;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        _wicklow = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        _kildare = (await geography.AddAsync("Kildare", region, null)).Place!.Id;
        _town = (await geography.AddAsync("Rathdrum", region, _wicklow)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _murphys = (await customers.AddLocationAsync(customer, "Murphy's", _town)).Location!.Id;
        _byrnes = (await customers.AddLocationAsync(customer, "Byrne's", _town)).Location!.Id;
        var reps = new RepStore(_db);
        var workingDays = new RepWorkingDayStore(_db, reps);
        var calendar = new BusinessCalendar(_clock);
        var products = new RepProductStore(_db, _clock);
        _coverage = new CoverageStore(_db, geography, reps, _clock);
        _batches = new BatchStore(_db, _coverage, reps, _clock);
        _decisions = new AbsenceVisitStore(_db, reps, _clock);
        _absences = new PlannedAbsenceStore(_db, reps, workingDays, _decisions, _clock);
        _schedule = new VisitScheduleStore(_db, _coverage, _clock);
        _planner = new PlannerStore(_db, new LocationSetupStore(_db), workingDays, calendar);
        _home = new RepHomeStore(_db, calendar);
        _locations = new RepLocationStore(
            _db, _coverage, new LocationPositionStore(_db, _coverage, _clock),
            new TemporaryClosureStore(_db, _coverage, _clock), products,
            new ChainStore(_db, _coverage, products, calendar), calendar);
        _calls = new CallStore(_db, _coverage, products, _clock);
        _digest = new CycleEndStore(_db, _clock);
        await AssignAsync(CoverageLevel.County, _wicklow, Colm);
        await AddVisitAsync(_murphys, 5, 16, 13);
        await AddVisitAsync(_byrnes, 5, 16, 13);
    }

    [Fact]
    public async Task Should_MoveOneAndLeaveTheOther_When_TheManagerChoosesForEach()
    {
        await BatchAsync(Colm, Aoife, leaveAt: [_byrnes]);

        // Aoife inherits the visit at Murphy's, and chooses her own day.
        PlannedLocation inherited = Assert.Single((await PlannerAsync(Aoife)).Locations);
        PlannedVisit moved = Assert.Single(inherited.Visits);
        Assert.Equal((_murphys, "Colm", false), (inherited.Location.Id, moved.InheritedFrom, moved.IsLeft));
        Assert.Equal((null, true), (moved.ScheduledOn, moved.NeedsDay));
        Assert.Empty(await _home.ReadLeftAsync(Aoife.Id));

        // Colm keeps the visit at Byrne's with its day, and can work there but not at Murphy's.
        LeftVisit left = Assert.Single(await _home.ReadLeftAsync(Colm.Id));
        Assert.Equal((_byrnes, "Aoife", Oct(13)), (left.LocationId, left.OwnerName, left.ScheduledOn));
        PlannedVisit kept = Assert.Single(Assert.Single((await PlannerAsync(Colm)).Locations).Visits);
        Assert.Equal((true, null), (kept.IsLeft, kept.InheritedFrom));
        Assert.True(await _coverage.IsAssignedAsync(_byrnes, Colm.Id));
        Assert.False(await _coverage.IsAssignedAsync(_murphys, Colm.Id));
        RepLocationMatch match = Assert.Single((await _locations.SearchAsync(Colm.Id, null, null))!.Items);
        Assert.Equal((_byrnes, true), (match.Id, match.IsFinishing));

        // Each sees at the location what the other does.
        RepLocation colms = (await _locations.FindAsync(_byrnes, Colm.Id))!;
        Assert.Equal((true, new RepHandover("Aoife", true)), (colms.IsAssigned, colms.Handover));
        Assert.Null(Assert.Single(colms.VisitsDue).FinishedBy);
        RepLocation aoifes = (await _locations.FindAsync(_byrnes, Aoife.Id))!;
        Assert.Equal(("Colm", null), (Assert.Single(aoifes.VisitsDue).FinishedBy, aoifes.Handover));
        Assert.Equal(
            "Colm", Assert.Single((await _locations.FindAsync(_murphys, Aoife.Id))!.VisitsDue).InheritedFrom);
        IReadOnlyList<VisitDueSummary> managers = await new VisitDueStore(_db, _clock).ListAsync(_byrnes);
        Assert.Equal(("Colm", null), (Assert.Single(managers).FinishedBy, managers[0].InheritedFrom));
    }

    [Fact]
    public async Task Should_ListEachVisitOnceOnHome_When_ItIsScheduledForToday()
    {
        await BatchAsync(Colm, Aoife, leaveAt: [_byrnes]);
        await ScheduleAsync(_murphys, Aoife, null, 13);
        _clock.Advance(TimeSpan.FromDays(5));

        TodaysVisit left = Assert.Single((await _home.ReadTodayAsync(Colm.Id)).Visits);
        Assert.Equal((_byrnes, true, null), (left.LocationId, left.IsLeft, left.MadeAt));
        Assert.Empty(await _home.ReadLeftAsync(Colm.Id));
        Assert.Empty(await _home.ReadUpcomingAsync(Colm.Id));
        TodaysVisit inherited = Assert.Single((await _home.ReadTodayAsync(Aoife.Id)).Visits);
        Assert.Equal((_murphys, false, "Colm"), (inherited.LocationId, inherited.IsLeft, inherited.Due.InheritedFrom));

        // The new owner can make a visit that was left with somebody else.
        await CallAsync(_byrnes, Aoife);

        TodaysVisit done = Assert.Single((await _home.ReadTodayAsync(Colm.Id)).Visits);
        Assert.Equal((VisitDueState.Done, "Aoife", null), (done.Due.State, done.MadeBy, done.Activity));
        Assert.Equal(_byrnes, Assert.Single((await _home.ReadTodayAsync(Aoife.Id)).Activities).LocationId);
    }

    [Fact]
    public async Task Should_NameWhoIsOffOnHome_When_ACoveredVisitIsScheduledForToday()
    {
        await CoverBothAsync();
        await ScheduleAsync(_byrnes, Brian, null, 14);
        _clock.Advance(TimeSpan.FromDays(6));

        TodaysVisit covered = Assert.Single((await _home.ReadTodayAsync(Brian.Id)).Visits);

        // The other visit needs a day, so it stays on the list of covers.
        Assert.Equal((_byrnes, "Colm"), (covered.LocationId, covered.CoverForRepName));
        Assert.Equal(_murphys, Assert.Single(await _home.ReadCoveringAsync(Brian.Id)).LocationId);
        Assert.Empty(await _home.ReadUpcomingAsync(Brian.Id));
        Assert.Empty((await _home.ReadTodayAsync(Colm.Id)).Visits);
        Assert.Empty(await _home.ReadUpcomingAsync(Colm.Id));
    }

    [Fact]
    public async Task Should_EndTheAccessAfterTheLastDay_When_TheLeftVisitIsMade()
    {
        await BatchAsync(Colm, Aoife, leaveAt: [_byrnes]);
        _clock.Advance(TimeSpan.FromDays(5));

        await CallAsync(_byrnes, Colm);

        Assert.Empty(await _home.ReadLeftAsync(Colm.Id));
        Assert.True(Assert.Single(Assert.Single((await PlannerAsync(Colm)).Locations).Visits).IsLeft);
        Assert.Equal(new RepHandover("Aoife", false), (await _locations.FindAsync(_byrnes, Colm.Id))!.Handover);
        _clock.Advance(TimeSpan.FromDays(3));
        Assert.True(await _coverage.IsAssignedAsync(_byrnes, Colm.Id));
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.False(await _coverage.IsAssignedAsync(_byrnes, Colm.Id));
        Assert.False((await _locations.FindAsync(_byrnes, Colm.Id))!.IsAssigned);
    }

    [Fact]
    public async Task Should_KeepAccessForTheRestOfTheDay_When_TheLeftVisitIsMadeLate()
    {
        await BatchAsync(Colm, Aoife, leaveAt: [_byrnes]);
        _clock.Advance(TimeSpan.FromDays(20));
        Assert.True(await _coverage.IsAssignedAsync(_byrnes, Colm.Id));

        await CallAsync(_byrnes, Colm);

        Assert.True(await _coverage.IsAssignedAsync(_byrnes, Colm.Id));
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.False(await _coverage.IsAssignedAsync(_byrnes, Colm.Id));
    }

    [Fact]
    public async Task Should_EndTheAccessAtOnce_When_TheNewOwnerMakesTheVisit()
    {
        await BatchAsync(Colm, Aoife, leaveAt: [_byrnes]);

        await CallAsync(_byrnes, Aoife);

        Assert.Empty(await _home.ReadLeftAsync(Colm.Id));
        Assert.False(await _coverage.IsAssignedAsync(_byrnes, Colm.Id));
    }

    [Fact]
    public async Task Should_AskTheRepWhoFinishes_When_TheLeftVisitIsNotMadeInTime()
    {
        await BatchAsync(Colm, Aoife, leaveAt: [_byrnes]);
        _clock.Advance(TimeSpan.FromDays(10));

        EndedVisit left = Assert.Single((await _digest.ReadAsync(Colm.Id)).Waiting);
        Assert.Equal((_byrnes, true), (left.Location.Id, left.IsLeft));
        EndedVisit inherited = Assert.Single((await _digest.ReadAsync(Aoife.Id)).Waiting);
        Assert.Equal((_murphys, false), (inherited.Location.Id, inherited.IsLeft));

        await _digest.SettleAsync(Colm.Id, [new VisitSettlement(left.Id, CycleEndDecision.Missed)], true);

        Assert.False(await _coverage.IsAssignedAsync(_byrnes, Colm.Id));
    }

    [Fact]
    public async Task Should_LetOnlyTheRepWhoFinishesChooseTheDay_When_TheVisitIsLeft()
    {
        await BatchAsync(Colm, Aoife, leaveAt: [_byrnes]);

        Assert.Equal(ScheduleVisitStatus.VisitChanged, await ScheduleAsync(_byrnes, Aoife, 13, 14));
        Assert.Equal(ScheduleVisitStatus.Saved, await ScheduleAsync(_byrnes, Colm, 13, 14));
        Assert.Equal(ScheduleVisitStatus.NotFound, await ScheduleAsync(_murphys, Colm, null, 14));
        Assert.Equal(ScheduleVisitStatus.Saved, await ScheduleAsync(_murphys, Aoife, null, 15));
    }

    [Fact]
    public async Task Should_MoveOpenVisitsWithoutTheirDay_When_NobodyWasAsked()
    {
        await AssignAsync(CoverageLevel.Town, _town, Aoife);
        await AssertAllMovedAsync(Aoife, "Colm");

        await ScheduleAsync(_murphys, Aoife, null, 14);
        var transfers = new TransferStore(_db, _coverage, new RepStore(_db), _clock);
        Assert.Equal(TransferStatus.Transferred, await transfers.TransferAsync(
            Aoife.Id, Brian, [new PlaceKey(CoverageLevel.Town, _town)], new AgreedTransfer(2, []), "manager"));

        await AssertAllMovedAsync(Brian, "Aoife");
        Assert.Empty((await PlannerAsync(Aoife)).Locations);
    }

    [Theory]
    [InlineData("County")]
    [InlineData("Town")]
    [InlineData("Location")]
    public async Task Should_LeaveTheChosenVisit_When_AnAreaIsTransferred(string levelName)
    {
        CoverageLevel level = Enum.Parse<CoverageLevel>(levelName);
        // A place has to be the rep's own to be transferred, and a Location only is when it is assigned by itself.
        await AssignAsync(CoverageLevel.Location, _byrnes, Colm);
        PlaceKey[] places = level switch
        {
            CoverageLevel.County => [new PlaceKey(level, _wicklow)],
            CoverageLevel.Town => [new PlaceKey(level, _town)],
            _ => [new PlaceKey(level, _byrnes)]
        };
        var transfers = new TransferStore(_db, _coverage, new RepStore(_db), _clock);
        TransferImpact impact = (await transfers.PreviewAsync(Colm.Id, places))!;
        int[] moving = level == CoverageLevel.Location ? [_byrnes] : [_murphys, _byrnes];
        Assert.Equal(moving.Length, impact.Visits.Count);
        Assert.Equal(moving.Order(), impact.Visits.Items.Select(item => item.At.Location.Id).Order());
        Assert.All(impact.Visits.Items, item => Assert.Equal((Oct(16), Oct(13)), (item.Visit.EndsOn, item.Visit.ScheduledOn)));

        Assert.Equal(TransferStatus.Transferred, await transfers.TransferAsync(
            Colm.Id, Aoife, places, new AgreedTransfer(moving.Length, []), "manager", new VisitChoice(false, [_byrnes])));

        Dictionary<int, VisitDue> visits = (await VisitsAsync()).ToDictionary(due => due.LocationId);
        Assert.Equal(("rep-colm", null, Oct(13)), Describe(visits[_byrnes]));
        Assert.Equal(
            level == CoverageLevel.Location ? (null, null, Oct(13)) : (null, "rep-colm", null), Describe(visits[_murphys]));
    }

    [Fact]
    public async Task Should_LeaveEveryVisit_When_AnAreaIsAssignedToAnotherRep()
    {
        var town = new PlaceKey(CoverageLevel.Town, _town);
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            town, Aoife, "manager", [new ExpectedMove(Colm.Id, 2)], new VisitChoice(true, null)));

        Assert.All(await VisitsAsync(), due => Assert.Equal(("rep-colm", null, Oct(13)), Describe(due)));
        Assert.Equal(2, (await _home.ReadLeftAsync(Colm.Id)).Count);

        // Moving them from now on takes them from the rep who was to finish them.
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            town, Brian, "manager", [new ExpectedMove(Aoife.Id, 2)], new VisitChoice(false, [])));
        await AssertAllMovedAsync(Brian, "Colm");
    }

    [Fact]
    public async Task Should_OnlyAskAboutVisitsThatMove_When_APartIsAssignedMoreSpecifically()
    {
        int region = await _db.Counties.Where(c => c.Id == _wicklow).Select(c => c.RegionId).SingleAsync();

        // Colm's County stays with him when its Region goes to somebody else.
        Assert.Equal((0, 2), (await CountAsync(CoverageLevel.Region, region), await CountAsync(CoverageLevel.County, _wicklow)));
        await AssignAsync(CoverageLevel.Location, _murphys, Brian);
        Assert.Equal((1, 1), (await CountAsync(CoverageLevel.County, _wicklow), await CountAsync(CoverageLevel.Town, _town)));
        Assert.Equal(1, await CountAsync(CoverageLevel.Location, _murphys));
        await AssignAsync(CoverageLevel.Town, _town, Aoife);
        Assert.Equal((0, 1), (await CountAsync(CoverageLevel.County, _wicklow), await CountAsync(CoverageLevel.Town, _town)));

        async Task<int> CountAsync(CoverageLevel level, int id)
        {
            MovingVisits visits = await _coverage.ReadMovingVisitsAsync(new PlaceKey(level, id));
            Assert.Equal(visits.Count, visits.Items.Count);
            return visits.Count;
        }
    }

    [Fact]
    public async Task Should_OnlyCountTheVisits_When_TheyAreTooManyToChooseFrom()
    {
        int customer = await _db.Locations.Where(l => l.Id == _murphys).Select(l => l.CustomerId).SingleAsync();
        Location[] shops =
        [
            .. Enumerable.Range(0, BatchLimits.MaxLocations - 1).Select(i => new Location
            {
                Name = $"Shop {i}", NormalizedName = $"SHOP {i}", CustomerId = customer, TownId = _town
            })
        ];
        _db.Locations.AddRange(shops);
        await _db.SaveChangesAsync();
        _db.VisitDues.AddRange(shops.Select(shop => new VisitDue
        {
            LocationId = shop.Id, StartsOn = Oct(5), EndsOn = Oct(16), State = VisitDueState.Open
        }));
        await _db.SaveChangesAsync();

        MovingVisits visits = await _coverage.ReadMovingVisitsAsync(new PlaceKey(CoverageLevel.Town, _town));

        Assert.Equal((BatchLimits.MaxLocations + 1, 0), (visits.Count, visits.Items.Count));
    }

    [Fact]
    public async Task Should_MoveOpenVisits_When_TheTownMovesToAnotherRepsCounty()
    {
        await AssignAsync(CoverageLevel.County, _kildare, Aoife);
        var moves = new TownMoveStore(_db, new GeographyStore(_db), _coverage, _clock);

        Assert.Equal(MoveTownStatus.Moved, await moves.MoveAsync(
            _town, _kildare, new AgreedTownMove(_wicklow, 2, 2, Colm.Id, Aoife.Id), "head-office"));

        await AssertAllMovedAsync(Aoife, "Colm");
    }

    [Fact]
    public async Task Should_GiveBothVisitsBack_When_TheBatchIsReversed()
    {
        int batch = await BatchAsync(Colm, Aoife, leaveAt: [_byrnes]);
        await ScheduleAsync(_murphys, Aoife, null, 14);
        var reversals = new BatchReversalStore(_db, _batches, _clock);
        HashSet<string> reps = [Colm.Id, Aoife.Id];
        BatchReturns returns = (await reversals.PreviewAsync(batch, reps))!;

        Assert.NotNull(await reversals.ReverseAsync(
            batch, reps, [.. returns.Locations.Select(item => item.Key!)], "manager"));

        // The one that was left never went away, so it keeps its day and is an ordinary visit again.
        VisitDue[] visits = await VisitsAsync();
        Assert.Equal((null, null, Oct(13)), Describe(visits.Single(due => due.LocationId == _byrnes)));
        Assert.Equal((null, Aoife.Id, null), Describe(visits.Single(due => due.LocationId == _murphys)));
        Assert.Empty(await _home.ReadLeftAsync(Colm.Id));
        Assert.Equal(2, (await PlannerAsync(Colm)).Locations.Count);
    }

    [Fact]
    public async Task Should_LeaveTheChosenVisit_When_TheBatchIsReversed()
    {
        int batch = await BatchAsync(Colm, Aoife, leaveAt: []);
        await ScheduleAsync(_murphys, Aoife, null, 14);
        var store = new BatchReversalStore(_db, _batches, _clock);
        HashSet<string> reps = [Colm.Id, Aoife.Id];

        BatchReturns shown = (await store.PreviewAsync(batch, reps))!;
        Assert.All(shown.Locations, item => Assert.Equal((true, Oct(16)), (item.CanLeaveVisit, item.Visit?.EndsOn)));
        Assert.NotNull(await store.ReverseAsync(batch, reps, KeysOf(shown), "manager", new HashSet<int> { _murphys }));

        Dictionary<int, VisitDue> visits = (await VisitsAsync()).ToDictionary(due => due.LocationId);
        Assert.Equal((Aoife.Id, Colm.Id, Oct(14)), Describe(visits[_murphys]));
        Assert.Equal((null, Aoife.Id, null), Describe(visits[_byrnes]));
        Assert.Equal(_murphys, Assert.Single(await _home.ReadLeftAsync(Aoife.Id)).LocationId);
    }

    [Fact]
    public async Task Should_NotAskAboutAVisit_When_TheRepWhoGetsTheLocationBackHasIt()
    {
        int batch = await BatchAsync(Colm, Aoife, leaveAt: [_murphys]);
        var store = new BatchReversalStore(_db, _batches, _clock);
        HashSet<string> reps = [Colm.Id, Aoife.Id];

        BatchReturns shown = (await store.PreviewAsync(batch, reps))!;
        Assert.Equal(_byrnes, Assert.Single(shown.Locations, item => item.Visit is not null).Item.Location.Id);
        Assert.NotNull(await store.ReverseAsync(batch, reps, KeysOf(shown), "manager", new HashSet<int>()));

        // Colm had chosen the day, and owns the shop again.
        VisitDue kept = (await VisitsAsync()).Single(due => due.LocationId == _murphys);
        Assert.Equal((null, null, Oct(13)), Describe(kept));
    }

    [Fact]
    public async Task Should_OnlyMoveVisitsBack_When_TheRepWhoHasThemIsNoLongerARep()
    {
        int batch = await BatchAsync(Colm, Aoife, leaveAt: []);
        var store = new BatchReversalStore(_db, _batches, _clock);
        HashSet<string> reps = [Colm.Id];

        BatchReturns shown = (await store.PreviewAsync(batch, reps))!;
        Assert.All(shown.Locations, item => Assert.True(item is { Visit: not null, CanLeaveVisit: false }));
        Assert.Null(await store.ReverseAsync(batch, reps, KeysOf(shown), "manager", new HashSet<int> { _murphys }));
        Assert.True(await _coverage.IsAssignedAsync(_murphys, Aoife.Id));

        Assert.NotNull(await store.ReverseAsync(batch, reps, KeysOf(shown), "manager", new HashSet<int>()));
        await AssertAllMovedAsync(Colm, "Aoife");
    }

    [Fact]
    public async Task Should_KeepOrTakeALeftVisit_When_TheLocationGoesToAThirdRep()
    {
        await BatchAsync(Colm, Aoife, leaveAt: [_murphys, _byrnes]);

        // Nobody is asked, so what was decided stays.
        await AssignAsync(CoverageLevel.Location, _murphys, Brian);
        Assert.Equal((Colm.Id, null, Oct(13)), Describe((await VisitsAsync()).Single(due => due.LocationId == _murphys)));

        // The manager is told who has it, and moves it.
        ReassignableLocations found = await _batches.FindLocationsAsync(
            Aoife.Id, new LocationFilter(null, null, null, null, null));
        Assert.Equal(new OpenVisit(_byrnes, Oct(16), false, Oct(13), "Colm"), Assert.Single(found.OpenVisits));
        Assert.NotNull(await _batches.ReassignAsync(
            "Cover", Aoife.Id, Brian, [_byrnes], "manager", new HashSet<int>()));
        Assert.Equal((null, Colm.Id, null), Describe((await VisitsAsync()).Single(due => due.LocationId == _byrnes)));
        Assert.False(await _coverage.IsAssignedAsync(_byrnes, Colm.Id));
    }

    [Fact]
    public async Task Should_OnlyHandOverWhatIsOpen_When_OtherVisitsAreDoneOrToCome()
    {
        await _db.VisitDues.ExecuteDeleteAsync();
        await AddVisitAsync(_murphys, -9, 4, null, VisitDueState.Missed);
        await AddVisitAsync(_murphys, 19, 30, null);
        await AddVisitAsync(_byrnes, 5, 16, 6);
        await AddVisitAsync(_byrnes, 19, 30, 20);

        // Byrne's needs one visit, however many it completes. Murphy's needs none yet.
        ReassignableLocations found = await _batches.FindLocationsAsync(
            Colm.Id, new LocationFilter(null, null, null, null, null));
        Assert.Equal(new OpenVisit(_byrnes, Oct(16), false, Oct(20), null), Assert.Single(found.OpenVisits));
        await BatchAsync(Colm, Aoife, leaveAt: [_murphys, _byrnes]);

        VisitDue[] visits = await VisitsAsync();
        Assert.All(visits.Where(due => due.LocationId == _murphys), due => Assert.Equal((null, null, null), Describe(due)));
        Assert.All(visits.Where(due => due.LocationId == _byrnes), due => Assert.Equal(Colm.Id, due.LeftWithId));
    }

    [Fact]
    public async Task Should_KeepTheCover_When_TheVisitStaysWithTheRepWhoIsOff()
    {
        int absence = await CoverBothAsync();
        await ScheduleAsync(_byrnes, Brian, null, 14);

        await BatchAsync(Colm, Aoife, leaveAt: [_byrnes]);

        // Brian still makes the one at Byrne's for Colm. The one at Murphy's is not Colm's any more.
        VisitCover cover = await _db.CoversNow(Oct(8)).SingleAsync();
        Assert.Equal((_byrnes, Brian.Id, "Colm"), (cover.LocationId, cover.RepId, cover.AbsentRepName));
        Assert.Equal(Oct(14), (await VisitsAsync()).Single(due => due.LocationId == _byrnes).ScheduledOn);
        Assert.Empty(await _home.ReadLeftAsync(Colm.Id));
        Assert.Equal([_byrnes], (await _decisions.FindAsync(absence))!.Visits.Select(visit => visit.Location.Id));
        Assert.False(await _coverage.IsAssignedAsync(_murphys, Brian.Id));
    }

    [Fact]
    public async Task Should_KeepTheDay_When_TheCoveringRepBecomesTheOwner()
    {
        await CoverBothAsync();
        await ScheduleAsync(_byrnes, Brian, null, 14);

        await BatchAsync(Colm, Brian, leaveAt: []);

        Assert.Equal((null, Colm.Id, Oct(14)), Describe((await VisitsAsync()).Single(due => due.LocationId == _byrnes)));
        Assert.Empty(await _db.CoversNow(Oct(8)).ToListAsync());
    }

    [Fact]
    public async Task Should_AskAboutTheVisitForTheRepWhoFinishes_When_TheyAreOff()
    {
        await BatchAsync(Colm, Aoife, leaveAt: [_byrnes]);

        int colms = await RecordAsync(Colm, 12, 16), aoifes = await RecordAsync(Aoife, 12, 16);

        AffectedVisit left = Assert.Single((await _decisions.FindAsync(colms))!.Visits);
        Assert.Equal((_byrnes, Oct(13)), (left.Location.Id, left.WasScheduledOn));
        Assert.Equal(_murphys, Assert.Single((await _decisions.FindAsync(aoifes))!.Visits).Location.Id);
    }

    [Fact]
    public async Task Should_NotGiveTheOwnerTheOtherRepsDay_When_TheVisitPlanChanges()
    {
        await BatchAsync(Colm, Aoife, leaveAt: [_byrnes]);
        var dues = new VisitDueStore(_db, _clock);

        await new VisitPlanStore(_db, new LocationSetupStore(_db), dues, _clock).SetAsync(
            _byrnes, new VisitPlan(2, null, Oct(8)), new VisitPlan(null, null, null), "manager");

        Assert.All(
            (await VisitsAsync()).Where(due => due.LocationId == _byrnes),
            due => Assert.Equal((null, null, null), Describe(due)));
        Assert.False(await _coverage.IsAssignedAsync(_byrnes, Colm.Id));
    }

    private static DateOnly Oct(int day) => new DateOnly(2026, 10, 1).AddDays(day - 1);

    private static (string? LeftWith, string? InheritedFrom, DateOnly? Day) Describe(VisitDue due) =>
        (due.LeftWithId, due.InheritedFromId, due.ScheduledOn);

    private static string[] KeysOf(BatchReturns shown) => [.. shown.Locations.Select(item => item.Key!)];

    private Task<VisitDue[]> VisitsAsync() => _db.VisitDues.AsNoTracking().ToArrayAsync();

    private async Task AssertAllMovedAsync(StaffMember rep, string from)
    {
        RepPlanner planner = await PlannerAsync(rep);
        Assert.Equal(2, planner.Locations.Count);
        Assert.All(planner.Locations.SelectMany(location => location.Visits), visit =>
            Assert.Equal((null, false, from), (visit.ScheduledOn, visit.IsLeft, visit.InheritedFrom)));
    }

    private Task<RepPlanner> PlannerAsync(StaffMember rep) => _planner.ReadAsync(rep.Id, Oct(13));

    private async Task<int> BatchAsync(StaffMember from, StaffMember to, int[] leaveAt) =>
        (await _batches.ReassignAsync(
            "Paternity cover", from.Id, to, [_murphys, _byrnes], "manager", leaveAt.ToHashSet()))!.Value;

    private async Task<int> CoverBothAsync()
    {
        int absence = await RecordAsync(Colm, 12, 13);
        AbsenceDecisions found = (await _decisions.FindAsync(absence))!;
        Assert.Equal(new DecideVisitsResult(DecideVisitsStatus.Decided, 2), await _decisions.DecideAsync(
            absence, found.Days, [.. found.Visits.Select(visit => visit.Id)],
            new VisitDecision(AbsenceDecision.Cover, CoveringRep: Brian), false, "manager"));
        return absence;
    }

    private async Task<int> RecordAsync(StaffMember rep, int first, int last)
    {
        Assert.Equal(
            RecordAbsenceStatus.Recorded,
            (await _absences.RecordAsync(rep, new AbsentDays(Oct(first), Oct(last), null), null, "manager")).Status);
        return await _db.PlannedAbsences.Where(absence => absence.RepId == rep.Id).Select(absence => absence.Id).SingleAsync();
    }

    private async Task<ScheduleVisitStatus> ScheduleAsync(int location, StaffMember rep, int? from, int day) =>
        (await _schedule.SetDayAsync(location, rep.Id, from is { } old ? Oct(old) : null, Oct(day), true)).Status;

    private async Task CallAsync(int location, StaffMember rep) => Assert.Equal(
        SaveCallStatus.Saved,
        (await _calls.SaveAsync(
            location, rep.Id, new CallSubmission(Guid.NewGuid(), CallChannel.InPerson, "Pitched", [], []))).Status);

    private async Task AssignAsync(CoverageLevel level, int id, StaffMember rep)
    {
        var place = new PlaceKey(level, id);
        await _coverage.AssignFromPreviewAsync(place, rep);
    }

    private async Task AddVisitAsync(
        int location, int startsOn, int endsOn, int? day, VisitDueState state = VisitDueState.Open)
    {
        _db.VisitDues.Add(new VisitDue
        {
            LocationId = location, StartsOn = Oct(startsOn), EndsOn = Oct(endsOn), State = state,
            ScheduledOn = day is { } chosen ? Oct(chosen) : null
        });
        await _db.SaveChangesAsync();
    }
}

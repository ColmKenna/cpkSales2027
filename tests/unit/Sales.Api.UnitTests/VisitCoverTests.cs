using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

/// <summary>Colm owns the shop and is off from Monday 12 to Wednesday 14 October. The visit is due by Friday 16.</summary>
public sealed class VisitCoverTests : IAsyncLifetime
{
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", null);
    private static readonly StaffMember Brian = new("rep-brian", "Brian", null);

    // Thursday.
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 8, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private AbsenceVisitStore _decisions = null!;
    private PlannedAbsenceStore _absences = null!;
    private VisitScheduleStore _schedule = null!;
    private PlannerStore _planner = null!;
    private RepHomeStore _home = null!;
    private RepLocationStore _locations = null!;
    private CallStore _calls = null!;
    private int _shop;
    private int _visit;
    private int _absence;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(customer, "Murphy's", town)).Location!.Id;
        var reps = new RepStore(_db);
        _coverage = new CoverageStore(_db, geography, reps, _clock);
        await AssignAsync(Colm, null);
        var workingDays = new RepWorkingDayStore(_db, reps);
        var calendar = new BusinessCalendar(_clock);
        var products = new RepProductStore(_db, _clock);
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
        _visit = await AddVisitAsync(5, 16);
        _absence = await RecordAsync(Colm, 12, 14);
        Assert.Empty((await _decisions.FindAsync(_absence))!.Visits);
        await SetDayAsync(Colm, null, 13, ScheduleVisitStatus.NotAllowed);
        await _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.ScheduledOn, Oct(13)));
        await RecordAsync(Colm, 12, 14);
        Assert.True((await FindAsync()).NeedsDecision);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_OpenTheLocationForTheWindow_When_AnotherRepCovers()
    {
        Assert.False(await _coverage.IsAssignedAsync(_shop, Aoife.Id));
        await _calls.SaveAsync(_shop, Colm.Id, Phone("Colm was here"));
        await CoverAsync(Aoife);

        Assert.True(await _coverage.IsAssignedAsync(_shop, Aoife.Id));
        Assert.Equal("Colm", (await _coverage.FindAsync(new PlaceKey(CoverageLevel.Location, _shop)))![^1].Owner!.RepName);
        CoveredVisit covering = Assert.Single(await _home.ReadCoveringAsync(Aoife.Id));
        Assert.Equal(("Murphy's", "Colm", Oct(16), Oct(16)),
            (covering.Location, covering.ForRepName, covering.Due.EndsOn, covering.CoverEndsOn));
        Assert.Empty(await _home.ReadCoveringAsync(Colm.Id));
        RepLocationMatch match = Assert.Single((await _locations.SearchAsync(Aoife.Id, "murphy", null))!.Items);
        Assert.Equal(("Colm", false), (match.CoveringFor, match.IsSpecialist));
        RepLocation hub = (await _locations.FindAsync(_shop, Aoife.Id))!;
        Assert.Equal((true, new RepCover("Colm", Oct(16))), (hub.IsAssigned, hub.Cover));
        Assert.Equal("Colm", Assert.Single(hub.Recent).RepName);
        Assert.Null((await _locations.FindAsync(_shop, Colm.Id))!.Cover);

        // Friday is the last day.
        _clock.Advance(TimeSpan.FromDays(8));
        Assert.True(await _coverage.IsAssignedAsync(_shop, Aoife.Id));
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.False(await _coverage.IsAssignedAsync(_shop, Aoife.Id));
        Assert.Null(await _locations.FindAsync(_shop, Aoife.Id));
        Assert.Empty(await _home.ReadCoveringAsync(Aoife.Id));
        Assert.Equal([_shop], await PlannedAsync(Colm));
    }

    [Fact]
    public async Task Should_LastUntilTheAbsenceEnds_When_TheVisitWasDueBefore()
    {
        await _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.EndsOn, Oct(11)));
        await CoverAsync(Aoife);

        Assert.Equal(Oct(14), Assert.Single(await _home.ReadCoveringAsync(Aoife.Id)).CoverEndsOn);
        await SetDayAsync(Aoife, null, 15, ScheduleVisitStatus.NotAllowed);
        await SetDayAsync(Aoife, null, 14, ScheduleVisitStatus.Saved);
    }

    [Fact]
    public async Task Should_MoveTheVisitToTheCoveringRepsPlanner_When_AnotherRepCovers()
    {
        await SetDayAsync(Colm, null, 9, ScheduleVisitStatus.Saved);
        await _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.ScheduledOn, (DateOnly?)null));
        await CoverAsync(Aoife);

        Assert.Empty(await PlannedAsync(Colm));
        Assert.Equal([_shop], await PlannedAsync(Aoife));
        await SetDayAsync(Brian, null, 13, ScheduleVisitStatus.NotFound);
        await SetDayAsync(Colm, null, 15, ScheduleVisitStatus.VisitChanged);

        // Colm's days off don't stop Aoife, but her own do, and so does the end of the cover.
        await SetDayAsync(Aoife, null, 13, ScheduleVisitStatus.Saved);
        RepPlanner planner = await _planner.ReadAsync(Aoife.Id, Oct(13));
        Assert.Equal(new RepCover("Colm", Oct(16)), Assert.Single(planner.Locations).Cover);
        Assert.Equal(
            [new HandedOverVisit(_shop, "Murphy's", "Rathdrum", "Aoife", Oct(13), Oct(16))],
            (await _planner.ReadAsync(Colm.Id, null)).HandedOver);
        Assert.Equal(ScheduleVisitStatus.Saved,
            (await _schedule.SetDurationAsync(_shop, Aoife.Id, Oct(13), 45)).Status);
        Assert.Equal(ScheduleVisitStatus.VisitChanged,
            (await _schedule.SetDurationAsync(_shop, Colm.Id, Oct(13), 60)).Status);
        ScheduleVisitResult late = await _schedule.SetDayAsync(_shop, Aoife.Id, Oct(13), Oct(17), true);
        Assert.Equal("Your cover for this visit ends before this day.", late.Problem);
        await RecordAsync(Aoife, 15, 15);
        await SetDayAsync(Aoife, 13, 15, ScheduleVisitStatus.NotAllowed);

        // Another absence of Colm's leaves her day alone.
        await RecordAsync(Colm, 12, 16, extend: true);
        Assert.Equal(Oct(13), await DayAsync());
    }

    [Fact]
    public async Task Should_KeepAccessUntilTheCoverEnds_When_TheVisitIsMade()
    {
        await CoverAsync(Aoife);
        await SetDayAsync(Aoife, null, 8, ScheduleVisitStatus.Saved);
        SaveCallResult call = await _calls.SaveAsync(
            _shop, Aoife.Id, Phone("New range") with { Channel = CallChannel.InPerson });

        Assert.Equal(SaveCallStatus.Saved, call.Status);
        VisitDue due = await _db.VisitDues.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal((VisitDueState.Done, call.CallId), (due.State, due.CallId));
        Assert.Empty(await _home.ReadCoveringAsync(Aoife.Id));
        Assert.True(await _coverage.IsAssignedAsync(_shop, Aoife.Id));

        // It stays on the planner of the rep who made it. She only sees her own Call at the location then.
        _clock.Advance(TimeSpan.FromDays(9));
        Assert.Equal([_shop], await PlannedAsync(Aoife, 8));
        Assert.Empty(await PlannedAsync(Colm, 8));
        RepLocation hub = (await _locations.FindAsync(_shop, Aoife.Id))!;
        Assert.Equal((false, null), (hub.IsAssigned, hub.Cover));
    }

    [Fact]
    public async Task Should_EndTheCoverAndItsDay_When_TheManagerDecidesOtherwise()
    {
        await CoverAsync(Aoife);
        await SetDayAsync(Aoife, null, 13, ScheduleVisitStatus.Saved);

        // Saying the same again changes nothing.
        await CoverAsync(Aoife);
        Assert.Equal(Oct(13), await DayAsync());
        await CoverAsync(Brian);
        Assert.Null(await DayAsync());
        Assert.False(await _coverage.IsAssignedAsync(_shop, Aoife.Id));
        await SetDayAsync(Brian, null, 13, ScheduleVisitStatus.Saved);
        await DecideAsync(new VisitDecision(AbsenceDecision.Keep));
        Assert.Null(await DayAsync());
        Assert.False(await _coverage.IsAssignedAsync(_shop, Brian.Id));
        Assert.Equal([_shop], await PlannedAsync(Colm));
    }

    [Fact]
    public async Task Should_EndTheCover_When_TheAbsenceIsRemovedOrTheLocationMoves()
    {
        await CoverAsync(Aoife);
        await SetDayAsync(Aoife, null, 13, ScheduleVisitStatus.Saved);
        await AssignAsync(Brian, Colm.Id);
        Assert.False(await _coverage.IsAssignedAsync(_shop, Aoife.Id));
        Assert.Equal([_shop], await PlannedAsync(Brian));

        // It does not come back with the location.
        await AssignAsync(Colm, Brian.Id);
        Assert.False(await _coverage.IsAssignedAsync(_shop, Aoife.Id));

        await CoverAsync(Aoife);
        await SetDayAsync(Aoife, null, 13, ScheduleVisitStatus.Saved);
        Assert.Equal(EndAbsenceStatus.Removed, await _absences.EndAsync(_absence, Days(12, 14), "manager"));
        Assert.False(await _coverage.IsAssignedAsync(_shop, Aoife.Id));
        Assert.Null(await DayAsync());
    }

    [Fact]
    public async Task Should_StayListedWithItsCover_When_TheRepIsBackEarly()
    {
        await _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.EndsOn, Oct(60)));
        await CoverAsync(Aoife);
        _clock.Advance(TimeSpan.FromDays(5));
        Assert.Equal(EndAbsenceStatus.Ended, await _absences.EndAsync(_absence, Days(12, 14), "manager"));

        // Longer than an absence is listed for a decision.
        _clock.Advance(TimeSpan.FromDays(40));
        RepAbsence listed = Assert.Single(await _absences.ListAsync());
        Assert.Equal((1, 0, 1), (listed.AffectedVisits, listed.UndecidedVisits, listed.CoveredVisits));
        Assert.True(await _coverage.IsAssignedAsync(_shop, Aoife.Id));
        await DecideAsync(new VisitDecision(AbsenceDecision.Keep));
        Assert.Empty(await _absences.ListAsync());
    }

    [Fact]
    public async Task Should_AskAgain_When_TheCoveringRepIsOffUntilItIsDue()
    {
        await CoverAsync(Aoife);
        await SetDayAsync(Aoife, null, 13, ScheduleVisitStatus.Saved);

        // She loses the day, but has time left on Friday.
        await RecordAsync(Aoife, 8, 15);
        Assert.Null(await DayAsync());
        Assert.False((await FindAsync()).NeedsDecision);
        await RecordAsync(Aoife, 8, 16, extend: true);
        Assert.True((await FindAsync()).NeedsDecision);
        Assert.Empty((await _decisions.FindAsync(await IdAsync(Aoife)))!.Visits);

        // The same when it is decided afterwards.
        Assert.Equal("The covering rep is off themselves until it is due. Choose another rep.",
            (await TryDecideAsync(new VisitDecision(AbsenceDecision.Cover, CoveringRep: Aoife))).Problem);
        await CoverAsync(Brian);
        Assert.False((await FindAsync()).NeedsDecision);
    }

    [Fact]
    public async Task Should_NotBringBackACover_When_ALaterAbsenceExtendsTheVisit()
    {
        await CoverAsync(Aoife);
        _clock.Advance(TimeSpan.FromDays(9));
        await SetDayAsync(Colm, null, 20, ScheduleVisitStatus.Saved);
        await RecordAsync(Colm, 19, 21);
        int second = await _db.PlannedAbsences.Where(a => a.StartsOn == Oct(19)).Select(a => a.Id).SingleAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(DecideVisitsStatus.Decided, (await _decisions.DecideAsync(
            second, Days(19, 21), [_visit], new VisitDecision(AbsenceDecision.Extend), false, "manager")).Status);

        Assert.False(await _coverage.IsAssignedAsync(_shop, Aoife.Id));
        Assert.Equal([_shop], await PlannedAsync(Colm));
    }

    [Fact]
    public async Task Should_HideTheVisitFromAnotherAbsence_When_ItIsCovered()
    {
        await _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.EndsOn, Oct(20)));
        await CoverAsync(Aoife);
        await SetDayAsync(Aoife, null, 20, ScheduleVisitStatus.Saved);
        await RecordAsync(Colm, 19, 21);

        Assert.Equal(Oct(20), await DayAsync());
        Assert.Equal([1, 0], (await _absences.ListAsync()).Select(absence => absence.AffectedVisits));
    }

    [Fact]
    public async Task Should_DropTheCoverAndItsDay_When_TheVisitPlanChanges()
    {
        await CoverAsync(Aoife);
        await SetDayAsync(Aoife, null, 13, ScheduleVisitStatus.Saved);
        var dues = new VisitDueStore(_db, _clock);
        await new VisitPlanStore(_db, new LocationSetupStore(_db), dues, _clock).SetAsync(
            _shop, new VisitPlan(2, null, Oct(8)), new VisitPlan(null, null, null), "manager");

        Assert.False(await _db.VisitDues.AnyAsync(due => due.Id == _visit || due.ScheduledOn != null,
            TestContext.Current.CancellationToken));
        Assert.False(await _coverage.IsAssignedAsync(_shop, Aoife.Id));
    }

    [Theory]
    [InlineData(5, 16, 14, 0, 0, null)]
    [InlineData(5, 7, 7, 0, 0, "It is too late to cover this visit. Extend its due date instead.")]
    [InlineData(5, 7, 8, 0, 0, null)]
    [InlineData(5, 18, 14, 8, 15, null)]
    [InlineData(5, 18, 14, 8, 16, "The covering rep is off themselves until it is due. Choose another rep.")]
    [InlineData(5, 18, 14, 9, 30, null)]
    [InlineData(12, 16, 14, 12, 16, "The covering rep is off themselves until it is due. Choose another rep.")]
    public void Should_SayWhyARepCannotCover_When_TheyHaveNoTime(
        int startsOn, int deadline, int absentUntil, int offFrom, int offUntil, string? problem) =>
        Assert.Equal(problem, AbsenceRules.FindCoverProblem(
            Oct(startsOn), Oct(deadline), Oct(absentUntil), Oct(8),
            offFrom == 0 ? [] : [(Oct(offFrom), Oct(offUntil))]));

    [Fact]
    public void Should_AddAbsencesUp_When_ACoveringRepHasSeveral() =>
        Assert.NotNull(AbsenceRules.FindCoverProblem(
            Oct(5), Oct(16), Oct(14), Oct(8), [(Oct(12), Oct(16)), (Oct(8), Oct(9))]));

    private static DateOnly Oct(int day) => new DateOnly(2026, 10, 1).AddDays(day - 1);

    private static AbsentDays Days(int first, int last) => new(Oct(first), Oct(last), null);

    private static CallSubmission Phone(string notes) => new(Guid.NewGuid(), CallChannel.Phone, notes, [], []);

    private Task CoverAsync(StaffMember rep) => DecideAsync(new VisitDecision(AbsenceDecision.Cover, CoveringRep: rep));

    private async Task DecideAsync(VisitDecision decision) =>
        Assert.Equal(new DecideVisitsResult(DecideVisitsStatus.Decided, 1), await TryDecideAsync(decision));

    private async Task<DecideVisitsResult> TryDecideAsync(VisitDecision decision) => await _decisions.DecideAsync(
        _absence, (await _decisions.FindAsync(_absence))!.Days, [_visit], decision, false, "manager");

    private async Task<AffectedVisit> FindAsync() => Assert.Single((await _decisions.FindAsync(_absence))!.Visits);

    private async Task SetDayAsync(StaffMember rep, int? from, int day, ScheduleVisitStatus expected) => Assert.Equal(
        expected,
        (await _schedule.SetDayAsync(_shop, rep.Id, from is { } old ? Oct(old) : null, Oct(day), true)).Status);

    private Task<DateOnly?> DayAsync() => _db.VisitDues.Where(due => due.Id == _visit).Select(due => due.ScheduledOn).SingleAsync();

    /// <summary>The locations on a rep's planner, in the week of a day.</summary>
    private async Task<int[]> PlannedAsync(StaffMember rep, int? day = null) =>
    [
        .. (await _planner.ReadAsync(rep.Id, day is { } shown ? Oct(shown) : null)).Locations
            .Select(location => location.Location.Id)
    ];

    private async Task<int> RecordAsync(StaffMember rep, int first, int last, bool extend = false)
    {
        RecordAbsenceResult result = await _absences.RecordAsync(
            rep, Days(first, last), extend ? Days(first, last) : null, "manager");
        Assert.Equal(RecordAbsenceStatus.Recorded, result.Status);
        return await IdAsync(rep);
    }

    private Task<int> IdAsync(StaffMember rep) =>
        _db.PlannedAbsences.Where(a => a.RepId == rep.Id).OrderBy(a => a.Id).Select(a => a.Id).FirstAsync();

    private async Task AssignAsync(StaffMember rep, string? from) => Assert.Equal(
        AssignStatus.Assigned,
        await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, _shop), rep, "manager", [new ExpectedMove(from, 1)]));

    private async Task<int> AddVisitAsync(int startsOn, int endsOn)
    {
        var due = new VisitDue
        {
            LocationId = _shop, StartsOn = Oct(startsOn), EndsOn = Oct(endsOn), State = VisitDueState.Open
        };
        _db.VisitDues.Add(due);
        await _db.SaveChangesAsync();
        return due.Id;
    }
}

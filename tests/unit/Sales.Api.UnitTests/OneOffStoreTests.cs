using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

/// <summary>
///     Colm owns Murphy's, where a recurring visit is due from Monday 5 to Sunday 11 October. It is Thursday 8 October.
///     Fiona asks for a one-off visit from today to Friday 16, unless a test says otherwise.
/// </summary>
public sealed class OneOffStoreTests : IAsyncLifetime
{
    private const string Fiona = "manager-fiona";
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", null);
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 8, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private BusinessCalendar _calendar = null!;
    private LocationSetupStore _setups = null!;
    private RepWorkingDayStore _workingDays = null!;
    private CoverageStore _coverage = null!;
    private OneOffStore _store = null!;
    private VisitScheduleStore _schedule = null!;
    private RepHomeStore _home = null!;
    private PlannerStore _planner = null!;
    private CallStore _calls = null!;
    private CallCorrectionStore _corrections = null!;
    private RepLocationStore _locations = null!;
    private int _shop, _customer, _recurring;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _calendar = new BusinessCalendar(_clock);
        var geography = new GeographyStore(_db);
        var reps = new RepStore(_db);
        var products = new RepProductStore(_db, _clock);
        _coverage = new CoverageStore(_db, geography, reps, _clock);
        _setups = new LocationSetupStore(_db);
        _workingDays = new RepWorkingDayStore(_db, reps);
        _store = new OneOffStore(_db, reps, _setups, new VisitDueStore(_db, _clock), _clock);
        _schedule = new VisitScheduleStore(_db, _coverage, _clock);
        _home = new RepHomeStore(_db, _calendar);
        _planner = new PlannerStore(_db, _setups, _workingDays, _calendar);
        _calls = new CallStore(_db, _coverage, products, _clock);
        _corrections = new CallCorrectionStore(_db, products);
        _locations = new RepLocationStore(
            _db, _coverage, new LocationPositionStore(_db, _coverage, _clock),
            new TemporaryClosureStore(_db, _coverage, _clock), products,
            new ChainStore(_db, _coverage, products, _calendar), _calendar);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        _customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(_customer, "Murphy's", town)).Location!.Id;
        await AssignAsync(Colm, null);
        var recurring = new VisitDue
        {
            LocationId = _shop, StartsOn = Oct(5), EndsOn = Oct(11), State = VisitDueState.Open
        };
        _db.VisitDues.Add(recurring);
        await _db.SaveChangesAsync();
        _recurring = recurring.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ShowWhoOwnsItAndWhatIsDueAlready_When_TheFormIsRead()
    {
        await AddRecurringAsync(Oct(23), Oct(30));
        await AddRecurringAsync(Oct(19), Oct(22));

        OneOffForm form = (await _store.ReadFormAsync(_shop))!;

        Assert.Equal((Oct(8), "Murphy's", Colm.Id, "Colm"), (form.Today, form.Location.Name, form.OwnerId, form.OwnerName));
        Assert.Equal([Oct(5), Oct(19)], form.VisitsDue.Select(due => due.StartsOn));
        Assert.Equal(4, form.ReasonTypes.Count);
        Assert.Null(form.Closure);
        Assert.Null(form.Minutes);
        Assert.Null(await _store.ReadFormAsync(999));
    }

    [Fact]
    public async Task Should_GiveTheVisitToTheOwner_When_NobodyElseIsChosen()
    {
        OneOffEntry entry = Entry(Colm);
        CreateOneOffResult created = await _store.CreateAsync(_shop, entry, Fiona);
        Assert.Equal(CreateOneOffStatus.Created, created.Status);

        // Sending it again creates no other.
        Assert.Equal(created, await _store.CreateAsync(_shop, entry, Fiona));
        VisitDue visit = await _db.VisitDues.AsNoTracking().SingleAsync(due => due.IsOneOff);
        Assert.Equal((created.Id!.Value, Oct(8), Oct(16), VisitDueState.Open), (visit.Id, visit.StartsOn, visit.EndsOn, visit.State));
        Assert.Null(visit.RoutedToId);
        Assert.Null(visit.CampaignId);

        // It is on Home and the planner at once, apart from the recurring visit.
        IReadOnlyList<UpcomingVisit> upcoming = await _home.ReadUpcomingAsync(Colm.Id);
        Assert.Equal([null, visit.Id], upcoming.Select(due => due.Due.OneOff?.Id));
        OneOffSummary about = upcoming[1].Due.OneOff!;
        Assert.Equal(("Order deadline", "Range order closes", Oct(13), 45),
            (about.ReasonType!.Name, about.Reason, about.SuggestedOn!.Value, about.Minutes!.Value));
        IReadOnlyList<PlannedLocation> stops = (await _planner.ReadAsync(Colm.Id, null)).Locations;
        Assert.Equal([null, about], stops.Select(stop => stop.OneOff));
        Assert.Equal([null, 45], stops.Select(stop => stop.Minutes));
        Assert.All(stops, stop => Assert.Single(stop.Visits));

        // It follows the location to another owner.
        await AssignAsync(Aoife, Colm.Id);
        Assert.Equal(visit.Id, (await _home.ReadUpcomingAsync(Aoife.Id))[1].Due.OneOff!.Id);
        Assert.Empty(await _home.ReadUpcomingAsync(Colm.Id));
    }

    [Fact]
    public async Task Should_LetAnotherRepMakeOnlyThisVisit_When_ItIsRoutedToThem()
    {
        int id = await CreateAsync(Entry(Aoife));

        Assert.Equal(Aoife.Id, (await _db.VisitDues.AsNoTracking().SingleAsync(due => due.Id == id)).RoutedToId);
        Assert.Equal(Colm.Id, (await _store.ReadFormAsync(_shop))!.OwnerId);
        Assert.Equal([id], (await _home.ReadUpcomingAsync(Aoife.Id)).Select(visit => visit.Due.OneOff?.Id));
        Assert.Equal([null], (await _home.ReadUpcomingAsync(Colm.Id)).Select(visit => visit.Due.OneOff?.Id));
        Assert.True((await _locations.FindAsync(_shop, Aoife.Id))!.IsAssigned);
        Assert.Equal("Aoife", Assert.Single((await _calls.ReadOneOffsAsync(_shop, Colm.Id, null))!).RoutedTo);

        // Cancelling takes the location away from her again. Doing it twice is safe.
        Assert.Equal(CancelOneOffStatus.Cancelled, await _store.CancelAsync(_shop, id, Fiona));
        Assert.Equal(CancelOneOffStatus.Cancelled, await _store.CancelAsync(_shop, id, Fiona));
        Assert.Null(await _locations.FindAsync(_shop, Aoife.Id));
        Assert.Empty(await _home.ReadUpcomingAsync(Aoife.Id));
    }

    [Fact]
    public async Task Should_SaveNothing_When_TheLocationIsNotAsTheManagerSawIt()
    {
        Assert.Equal(CreateOneOffStatus.LocationNotFound, (await _store.CreateAsync(999, Entry(Colm), Fiona)).Status);
        Assert.Equal(
            CreateOneOffStatus.UnknownReasonType,
            (await _store.CreateAsync(_shop, Entry(Colm) with { ReasonTypeId = 99 }, Fiona)).Status);
        Assert.Equal(
            CreateOneOffStatus.LocationChanged,
            (await _store.CreateAsync(_shop, Entry(Aoife) with { SeenOwnerId = null }, Fiona)).Status);
        await new PermanentClosureStore(_db, _clock).SetAsync(_customer, _shop, true, Fiona);
        Assert.Equal(CreateOneOffStatus.LocationChanged, (await _store.CreateAsync(_shop, Entry(Colm), Fiona)).Status);
        Assert.Equal(0, await _db.VisitRequests.CountAsync());
    }

    [Fact]
    public async Task Should_CancelOnlyAnOpenOneOff_When_TheManagerAsks()
    {
        int id = await CreateAsync(Entry(Colm));
        await CallAsync(CallChannel.InPerson, id);

        Assert.Equal(CancelOneOffStatus.NotOpen, await _store.CancelAsync(_shop, id, Fiona));
        Assert.Equal(CancelOneOffStatus.NotFound, await _store.CancelAsync(_shop, _recurring, Fiona));
        Assert.Equal(CancelOneOffStatus.NotFound, await _store.CancelAsync(999, id, Fiona));
        Assert.Equal(VisitDueState.Open, await StateAsync(_recurring));
    }

    [Fact]
    public async Task Should_ListItAtOnce_When_ItBeginsOrIsDueMuchLater()
    {
        int later = await CreateAsync(Entry(Colm) with { StartsOn = Oct(12), SuggestedOn = null });
        int far = await CreateAsync(Entry(Colm) with { EndsOn = Oct(8).AddMonths(2) });

        Assert.Equal([null, later, far], (await _home.ReadUpcomingAsync(Colm.Id)).Select(visit => visit.Due.OneOff?.Id));
    }

    [Fact]
    public async Task Should_PlanItApartFromTheUsualVisit_When_TheRepSchedules()
    {
        int id = await CreateAsync(Entry(Colm));

        Assert.Equal(ScheduleVisitStatus.Saved, (await SetDayAsync(id, null, Oct(8))).Status);
        Assert.Equal([(false, null, null), (true, Oct(8), null)], await PlansAsync());

        // Home has the one-off today, and the recurring visit is still to be planned.
        Assert.Equal(id, Assert.Single((await _home.ReadTodayAsync(Colm.Id)).Visits).Due.OneOff!.Id);
        Assert.Null(Assert.Single(await _home.ReadUpcomingAsync(Colm.Id)).Due.OneOff);
        Assert.Equal(ScheduleVisitStatus.Saved, (await _schedule.SetDurationAsync(_shop, Colm.Id, Oct(8), 90, id)).Status);
        Assert.Equal(ScheduleVisitStatus.VisitChanged, (await _schedule.SetDurationAsync(_shop, Colm.Id, Oct(8), 90)).Status);
        Assert.Equal([(false, null, null), (true, Oct(8), 90)], await PlansAsync());

        // Both on one day are two stops, which the rep can swap.
        Assert.Equal(ScheduleVisitStatus.Saved, (await SetDayAsync(null, null, Oct(8))).Status);
        Assert.Equal(new SequencedVisit("Murphy's", 1, 2), await _schedule.MoveInSequenceAsync(
            new VisitStop(_shop, id), Colm.Id, Oct(8), new VisitStop(_shop)));
        Assert.Equal([id, null], await TodayAsync());
        Assert.Equal(new SequencedVisit("Murphy's", 2, 2), await _schedule.MoveInSequenceAsync(
            new VisitStop(_shop, id), Colm.Id, Oct(8), null));
        Assert.Equal([null, id], await TodayAsync());
        Assert.Null(await _schedule.MoveInSequenceAsync(new VisitStop(_shop, _recurring), Colm.Id, Oct(8), null));
        Assert.Equal(ScheduleVisitStatus.VisitChanged, (await SetDayAsync(_recurring, null, Oct(9))).Status);

        async Task<IEnumerable<int?>> TodayAsync() =>
            (await _home.ReadTodayAsync(Colm.Id)).Visits.Select(visit => visit.Due.OneOff?.Id);
    }

    [Fact]
    public async Task Should_WarnWithTheReason_When_TheDayIsAfterTheDeadline()
    {
        int id = await CreateAsync(Entry(Colm));

        ScheduleVisitResult late = await SetDayAsync(id, null, Oct(19));

        Assert.Equal((ScheduleVisitStatus.Late, Oct(16)), (late.Status, late.DueBy!.Value));
        Assert.Equal("Range order closes", late.OneOff!.Reason);
        Assert.Null((await SetDayAsync(null, null, Oct(19))).OneOff);
        Assert.Equal([(false, null, null), (true, null, null)], await PlansAsync());
    }

    [Fact]
    public async Task Should_CompleteOnlyTheOneOff_When_TheCallWasForIt()
    {
        int id = await CreateAsync(Entry(Colm));
        CallOneOff offered = Assert.Single((await _calls.ReadOneOffsAsync(_shop, Colm.Id, null))!);
        Assert.Equal((id, Oct(16), false, true), (offered.OneOff.Id, offered.EndsOn, offered.IsOverdue, offered.IsWaiting));
        CallSubmission submission = Submission(CallChannel.InPerson, id);

        SaveCallResult saved = await _calls.SaveAsync(_shop, Colm.Id, submission);

        Assert.Equal((VisitDueState.Open, VisitDueState.Done), (await StateAsync(_recurring), await StateAsync(id)));

        // Sending it again finds the same call. Another can't be for the same visit, and not for a recurring one either.
        Assert.Equal(saved, await _calls.SaveAsync(_shop, Colm.Id, submission));
        Assert.Equal(
            SaveCallStatus.SavedDifferently,
            (await _calls.SaveAsync(_shop, Colm.Id, submission with { OneOffVisitId = null })).Status);
        Assert.Equal(
            SaveCallStatus.VisitChanged,
            (await _calls.SaveAsync(_shop, Colm.Id, Submission(CallChannel.InPerson, id))).Status);
        Assert.Equal(
            SaveCallStatus.VisitChanged,
            (await _calls.SaveAsync(_shop, Colm.Id, Submission(CallChannel.InPerson, _recurring))).Status);
        Assert.False(Assert.Single((await _calls.ReadOneOffsAsync(_shop, Colm.Id, id))!).IsWaiting);
        Assert.Empty((await _calls.ReadOneOffsAsync(_shop, Colm.Id, null))!);
        Assert.Null(await _calls.ReadOneOffsAsync(_shop, Aoife.Id, null));
    }

    [Fact]
    public async Task Should_LeaveTheOneOffDue_When_TheCallWasTheUsualVisit()
    {
        int id = await CreateAsync(Entry(Colm));

        await CallAsync(CallChannel.InPerson, null);

        Assert.Equal((VisitDueState.Done, VisitDueState.Open), (await StateAsync(_recurring), await StateAsync(id)));
    }

    [Fact]
    public async Task Should_CompleteTheOneOffLater_When_APhoneCallForItWasAVisitAfterAll()
    {
        int id = await CreateAsync(Entry(Colm));
        int call = await CallAsync(CallChannel.Phone, id);
        Assert.Equal((VisitDueState.Open, VisitDueState.Open), (await StateAsync(_recurring), await StateAsync(id)));

        Assert.Equal(CorrectCallStatus.Corrected, await _corrections.CorrectAsync(
            _shop, Colm.Id, call, new CallCorrection(0, CallChannel.InPerson, "Pitched", [])));

        Assert.Equal((VisitDueState.Open, VisitDueState.Done), (await StateAsync(_recurring), await StateAsync(id)));
    }

    [Fact]
    public async Task Should_NotCountForTheCycle_When_TheCallWasForTheOneOff()
    {
        int id = await CreateAsync(Entry(Colm));
        await CallAsync(CallChannel.InPerson, id);
        await _db.VisitDues.Where(due => due.Id == _recurring).ExecuteDeleteAsync();
        _db.ChangeTracker.Clear();
        _db.LocationVisitPlans.Add(new LocationVisitPlan
        {
            LocationId = _shop, EveryWeeks = 1, CycleStart = Oct(5), ChangedById = Fiona, ChangedAtUtc = _clock.GetUtcNow()
        });
        await _db.SaveChangesAsync();

        await new VisitDueStore(_db, _clock).GenerateAsync();

        VisitDue current = await _db.VisitDues.AsNoTracking().SingleAsync(due => !due.IsOneOff && due.StartsOn == Oct(5));
        Assert.Equal(VisitDueState.Open, current.State);
    }

    [Fact]
    public async Task Should_CountItAsAVisitOfItsOwn_When_TheManagerReadsTheOverview()
    {
        int id = await CreateAsync(Entry(Colm));
        await SetDayAsync(null, null, Oct(9));
        await SetDayAsync(id, null, Oct(9));
        await _workingDays.SetAsync(Colm, new WorkingDay(60, 15));
        var decisions = new AbsenceVisitStore(_db, new RepStore(_db), _clock);
        var team = new TeamVisitStore(
            _db, _coverage, new ManagedAreaStore(_db), _setups, _workingDays,
            new PlannedAbsenceStore(_db, new RepStore(_db), _workingDays, decisions, _clock), _calendar);

        TeamVisitDetails details = (await team.ReadAsync(Fiona, Colm.Id, null, everywhere: true))!;

        Assert.Equal([null, id], details.DueSoon.Select(visit => visit.OneOff?.Id));

        // The one-off's 45 minutes and travel to both, as nobody has said how long the usual visit takes.
        OverDay over = Assert.Single(details.OverDays);
        Assert.Equal((75, 60, 1), (over.Minutes, over.WorkingDayMinutes, over.WithoutDuration));
    }

    private static DateOnly Oct(int day) => new(2026, 10, day);

    private static OneOffEntry Entry(StaffMember rep) => new(
        Guid.NewGuid(), rep, Colm.Id, Oct(8), Oct(16), "Range order closes", 1, Oct(13), 45);

    private static CallSubmission Submission(CallChannel channel, int? oneOffId) =>
        new(Guid.NewGuid(), channel, "Pitched", [], []) { OneOffVisitId = oneOffId };

    private async Task<int> CreateAsync(OneOffEntry entry) => (await _store.CreateAsync(_shop, entry, Fiona)).Id!.Value;

    private async Task<int> CallAsync(CallChannel channel, int? oneOffId)
    {
        SaveCallResult saved = await _calls.SaveAsync(_shop, Colm.Id, Submission(channel, oneOffId));
        Assert.Equal(SaveCallStatus.Saved, saved.Status);
        _db.ChangeTracker.Clear();
        return saved.CallId!.Value;
    }

    private Task<VisitDueState> StateAsync(int id) =>
        _db.VisitDues.AsNoTracking().Where(due => due.Id == id).Select(due => due.State).SingleAsync();

    private Task<ScheduleVisitResult> SetDayAsync(int? oneOffId, DateOnly? from, DateOnly? day) =>
        _schedule.SetDayAsync(_shop, Colm.Id, from, day, isLateConfirmed: false, oneOffId);

    private async Task<IEnumerable<(bool, DateOnly?, int?)>> PlansAsync() =>
        (await _db.VisitDues.AsNoTracking().OrderBy(due => due.Id).ToListAsync())
        .Select(due => (due.IsOneOff, due.ScheduledOn, due.Minutes));

    private async Task AddRecurringAsync(DateOnly startsOn, DateOnly endsOn)
    {
        _db.VisitDues.Add(new VisitDue
        {
            LocationId = _shop, StartsOn = startsOn, EndsOn = endsOn, State = VisitDueState.Open
        });
        await _db.SaveChangesAsync();
    }

    private async Task AssignAsync(StaffMember rep, string? from) =>
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, _shop), rep, Fiona, [new ExpectedMove(from, 1)]));
}

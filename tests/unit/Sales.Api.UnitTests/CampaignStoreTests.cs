using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

/// <summary>
///     Fiona looks after Leinster, where Aoife owns two shops and a third has no rep. Colm owns one in Munster. It is
///     Thursday 8 October, and the campaigns are for visits from Monday 5 to Friday 16 unless a test says otherwise.
/// </summary>
public sealed class CampaignStoreTests : IAsyncLifetime
{
    private const string Fiona = "manager-fiona";
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", null);
    private static readonly StaffMember Brian = new("rep-brian", "Brian", null);
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);
    private static readonly HashSet<string> Reps = [Aoife.Id, Brian.Id, Colm.Id];
    private static readonly CampaignFilter Everywhere = new(null, null, null, null, null, null, null);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 8, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private ManagedAreaStore _areas = null!;
    private SpecialistStore _specialists = null!;
    private CampaignStore _store = null!;
    private RepWorkingDayStore _workingDays = null!;
    private AbsenceVisitStore _decisions = null!;
    private PlannedAbsenceStore _absences = null!;
    private RepHomeStore _home = null!;
    private RepLocationStore _locations = null!;
    private PlannerStore _planner = null!;
    private CallStore _calls = null!;
    private CallCorrectionStore _correct = null!;
    private int _customer, _leinster, _wicklow, _rathdrum, _arklow, _nobodys, _cobh, _sunCo, _other;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        var reps = new RepStore(_db);
        var calendar = new BusinessCalendar(_clock);
        var products = new RepProductStore(_db, _clock);
        _coverage = new CoverageStore(_db, geography, reps, _clock);
        _areas = new ManagedAreaStore(_db);
        _specialists = new SpecialistStore(_db, reps, products, _clock);
        _store = new CampaignStore(_db, _areas, reps, _clock);
        _workingDays = new RepWorkingDayStore(_db, reps);
        _decisions = new AbsenceVisitStore(_db, reps, _clock);
        _absences = new PlannedAbsenceStore(_db, reps, _workingDays, _decisions, _clock);
        _home = new RepHomeStore(_db, calendar);
        _locations = new RepLocationStore(
            _db, _coverage, new LocationPositionStore(_db, _coverage, _clock),
            new TemporaryClosureStore(_db, _coverage, _clock), products,
            new ChainStore(_db, _coverage, products, calendar), calendar);
        _planner = new PlannerStore(_db, new LocationSetupStore(_db), _workingDays, calendar);
        _calls = new CallStore(_db, _coverage, products, _clock);
        _correct = new CallCorrectionStore(_db, products);
        var customers = new CustomerStore(_db);
        _customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _leinster = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        _wicklow = (await geography.AddAsync("Wicklow", _leinster, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", _leinster, _wicklow)).Place!.Id;
        int munster = (await geography.AddAsync("Munster", null, null)).Place!.Id;
        int cork = (await geography.AddAsync("Cork", munster, null)).Place!.Id;
        int cobh = (await geography.AddAsync("Cobh", munster, cork)).Place!.Id;
        _rathdrum = (await customers.AddLocationAsync(_customer, "Rathdrum shop", town)).Location!.Id;
        _arklow = (await customers.AddLocationAsync(_customer, "Arklow shop", town)).Location!.Id;
        _nobodys = (await customers.AddLocationAsync(_customer, "Nobody's shop", town)).Location!.Id;
        _cobh = (await customers.AddLocationAsync(_customer, "Cobh shop", cobh)).Location!.Id;
        await AssignAsync(_rathdrum, Aoife, null);
        await AssignAsync(_arklow, Aoife, null);
        await AssignAsync(_cobh, Colm, null);
        Assert.True(await _areas.SetAsync(Fiona, [new PlaceKey(CoverageLevel.Region, _leinster)]));
        var sunCo = new Brand { Name = "SunCo", NormalizedName = "SUNCO" };
        var other = new Brand { Name = "Other", NormalizedName = "OTHER" };
        _db.Brands.AddRange(sunCo, other);
        await _db.SaveChangesAsync();
        (_sunCo, _other) = (sunCo.Id, other.Id);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_FindOpenLocations_When_Filtered()
    {
        Assert.Equal(4, (await FindAsync(Everywhere)).Matching);
        Assert.Equal([_arklow, _nobodys, _rathdrum], await IdsAsync(Everywhere with { MyArea = true }));
        Assert.Equal([_arklow, _nobodys, _rathdrum], await IdsAsync(Everywhere with { RegionId = _leinster }));
        Assert.Equal([_arklow, _nobodys, _rathdrum], await IdsAsync(Everywhere with { CountyId = _wicklow }));
        Assert.Equal([_cobh], await IdsAsync(Everywhere with { Search = "cobh" }));
        await CloseAsync(_rathdrum);
        _db.TemporaryClosures.Add(new TemporaryClosure
        {
            LocationId = _arklow, StartsOn = Oct(1), EndsOn = Oct(20), ChangedById = Fiona,
            ChangedAtUtc = _clock.GetUtcNow()
        });
        await _db.SaveChangesAsync();

        CampaignChoices found = await FindAsync(Everywhere with { MyArea = true });

        Assert.Equal([_arklow, _nobodys], found.Locations.Select(item => item.Location.Id));
        Assert.Equal(new ClosedDays(Oct(1), Oct(20)), found.Locations[0].Closure);
        Assert.Equal((Oct(8), true, 2), (found.Today, found.HasArea, found.Matching));
        Assert.Equal(4, found.ReasonTypes.Count);
    }

    [Fact]
    public async Task Should_FindTheSpecialistsForTheBrand_When_TheyMatch()
    {
        await SpecialiseAsync(Brian, _wicklow, _sunCo);
        await SpecialiseAsync(Colm, _wicklow, null);
        CampaignLocation arklow = await FindAsync(_arklow, _sunCo);
        Assert.Equal((Aoife.Id, true), (arklow.Owner!.Id, arklow.Owner.IsRep));
        Assert.Equal([Brian.Id, Colm.Id], arklow.Specialists.Select(rep => rep.Id));

        // One for a brand is not for a campaign about another brand, or about none.
        Assert.Equal([Colm.Id], (await FindAsync(_arklow, _other)).Specialists.Select(rep => rep.Id));
        Assert.Equal([Colm.Id], (await FindAsync(_arklow, null)).Specialists.Select(rep => rep.Id));
        Assert.Empty((await FindAsync(_cobh, _sunCo)).Specialists);
        CampaignLocation nobodys = await FindAsync(_nobodys, _sunCo);
        Assert.Null(nobodys.Owner);
        Assert.Equal(2, nobodys.Specialists.Count);

        // Who has lost the role makes no visits as a specialist. An owner keeps theirs.
        CampaignChoices later = await _store.FindLocationsAsync(
            Fiona, Everywhere with { BrandId = _sunCo }, new HashSet<string> { Brian.Id });
        CampaignLocation without = later.Locations.Single(item => item.Location.Id == _arklow);
        Assert.Equal([Brian.Id], without.Specialists.Select(rep => rep.Id));
        Assert.False(without.Owner!.IsRep);
    }

    [Fact]
    public async Task Should_CreateVisitsForEachRep_When_TheManagerConfirms()
    {
        await SpecialiseAsync(Brian, _wicklow, _sunCo);

        int id = await CreateAsync(
            Entry([Visit(_rathdrum, Brian), Visit(_arklow, Aoife), Visit(_nobodys, Colm, assign: true)], _sunCo));

        VisitDue[] visits = await _db.VisitDues.AsNoTracking().OrderBy(due => due.LocationId).ToArrayAsync();
        Assert.All(visits, due => Assert.Equal(
            (true, id, Oct(5), Oct(16), VisitDueState.Open),
            (due.IsOneOff, due.CampaignId, due.StartsOn, due.EndsOn, due.State)));
        Assert.Equal(
            [(_rathdrum, Brian.Id), (_arklow, null), (_nobodys, (string?)null)],
            visits.Select(due => (due.LocationId, due.RoutedToId)));
        Assert.Equal([_nobodys, _cobh], await _coverage.OwnedBy(Colm.Id).OrderBy(l => l.Id).Select(l => l.Id).ToArrayAsync());

        CampaignDetails details = (await _store.FindAsync(id))!;
        Assert.Equal(new CampaignListItem(id, "Autumn range launch", Oct(5), Oct(16), new CampaignProgress(3, 0, 0, 0, 0)), details.Campaign);
        Assert.Equal(("New sun care", "Range launch"), (details.About.Reason, details.About.ReasonType?.Name));
        Assert.Equal(
            [("Accepted", true), ("Closed", false)],
            details.Outcomes.Select(outcome => (outcome.Name, outcome.CompletesVisit)));
        Assert.Equal(
            [(_arklow, "Aoife"), (_nobodys, "Colm"), (_rathdrum, "Brian")],
            details.Visits.Select(visit => (visit.Location.Id, visit.RepName)));
        Assert.Equal(details.Campaign, Assert.Single((await _store.ListAsync(null)).Items));
        Assert.Empty((await _store.ListAsync(id)).Items);
        Assert.Null(await _store.FindAsync(id + 1));
    }

    [Fact]
    public async Task Should_CreateItOnce_When_TheSameCampaignIsSentAgain()
    {
        CampaignEntry entry = Entry([Visit(_nobodys, Colm, assign: true)]);
        int id = await CreateAsync(entry);
        Assert.Equal(id, await CreateAsync(entry));
        Assert.Equal(1, await _db.VisitDues.CountAsync());

        // Another campaign at the same location has a visit of its own.
        Assert.NotEqual(id, await CreateAsync(Entry([Visit(_nobodys, Colm)])));
        Assert.Equal(2, await _db.VisitDues.CountAsync());
    }

    [Fact]
    public async Task Should_SaveNothing_When_ALocationIsNotAsTheManagerSawIt()
    {
        await AssertRefusedAsync(Visit(_arklow, Brian));
        await AssertRefusedAsync(Visit(_arklow, Brian, assign: true));
        await AssertRefusedAsync(Visit(_nobodys, Colm));
        await AssertRefusedAsync(Visit(999, Colm));
        await CloseAsync(_arklow);
        await AssertRefusedAsync(Visit(_arklow, Aoife));
        await AssertRefusedAsync(
            Visit(_rathdrum, Aoife), CreateCampaignStatus.UnknownReasonType, reasonType: 99);

        async Task AssertRefusedAsync(
            CampaignVisitEntry visit,
            CreateCampaignStatus expected = CreateCampaignStatus.LocationsChanged,
            int reasonType = 2)
        {
            CampaignEntry entry = Entry([Visit(_rathdrum, Aoife), visit]) with { ReasonTypeId = reasonType };
            Assert.Equal(new CreateCampaignResult(expected), await _store.CreateAsync(entry, Reps, Fiona));
            Assert.Equal(0, await _db.VisitCampaigns.CountAsync());
            Assert.Equal(0, await _db.VisitDues.CountAsync());
        }
    }

    [Fact]
    public async Task Should_GiveTheSpecialistTheVisitAndAccess_When_ItIsRoutedToThem()
    {
        int specialist = await SpecialiseAsync(Brian, _wicklow, null);
        await CreateAsync(Entry([Visit(_rathdrum, Brian), Visit(_arklow, Aoife)]));

        Assert.Equal([_rathdrum], await PlannedAsync(Brian));
        Assert.Equal([_arklow], await PlannedAsync(Aoife));
        Assert.Equal(_rathdrum, Assert.Single(await _home.ReadUpcomingAsync(Brian.Id)).LocationId);
        await AssertOverviewAgreesAsync();

        // Each reads at the location who makes the visit, unless they do.
        Assert.Null(Assert.Single((await _locations.FindAsync(_rathdrum, Brian.Id))!.VisitsDue).RoutedTo);
        VisitDueSummary owners = Assert.Single((await _locations.FindAsync(_rathdrum, Aoife.Id))!.VisitsDue);
        Assert.Equal(("Brian", "Autumn range launch"), (owners.RoutedTo, owners.Campaign?.Name));

        // It stays theirs when they are no Specialist any more and the location goes to somebody else.
        await _specialists.EndAsync(specialist, Fiona);
        await AssignAsync(_rathdrum, Colm, Aoife.Id);
        await AssignAsync(_arklow, Colm, Aoife.Id);
        Assert.True(await _coverage.IsAssignedAsync(_rathdrum, Brian.Id));
        Assert.False(await _coverage.IsAssignedAsync(_arklow, Brian.Id));
        Assert.Equal([_rathdrum], await PlannedAsync(Brian));
        Assert.Equal([_arklow], await PlannedAsync(Colm));
        VisitDue routed = await _db.VisitDues.AsNoTracking().SingleAsync(due => due.LocationId == _rathdrum);
        Assert.Equal((Brian.Id, null, null), (routed.RoutedToId, routed.LeftWithId, routed.InheritedFromId));
        await AssertOverviewAgreesAsync();
    }

    [Fact]
    public async Task Should_CoverARoutedVisit_When_ItsRepIsOff()
    {
        await SpecialiseAsync(Brian, _wicklow, null);
        await CreateAsync(Entry([Visit(_rathdrum, Brian)]));
        Assert.Equal(RecordAbsenceStatus.Recorded, (await _absences.RecordAsync(
            Brian, new AbsentDays(Oct(9), Oct(20), null), null, Fiona)).Status);
        int absence = await _db.PlannedAbsences.Select(a => a.Id).SingleAsync();
        AbsenceDecisions found = (await _decisions.FindAsync(absence))!;
        AffectedVisit visit = Assert.Single(found.Visits);
        Assert.Equal("Autumn range launch", visit.Campaign?.Name);

        Assert.Equal(DecideVisitsStatus.Decided, (await _decisions.DecideAsync(
            absence, found.Days, [visit.Id], new VisitDecision(AbsenceDecision.Cover, CoveringRep: Colm), false, Fiona)).Status);

        Assert.Equal([_rathdrum], await PlannedAsync(Colm));
        Assert.Empty(await PlannedAsync(Brian));
        Assert.Equal("Colm", Assert.Single((await _store.FindAsync(1))!.Visits).RepName);
        await AssertOverviewAgreesAsync();
    }

    [Fact]
    public async Task Should_StayDue_When_ACallCompletesTheRecurringVisit()
    {
        await AddRecurringAsync(_rathdrum, 5, 11);
        await CreateAsync(Entry([Visit(_rathdrum, Aoife)]));
        IReadOnlyList<UpcomingVisit> before = await _home.ReadUpcomingAsync(Aoife.Id);
        Assert.Equal([null, "Autumn range launch"], before.Select(visit => visit.Due.Campaign?.Name));
        TeamVisitCounts counts = Assert.Single((await Overview().SummarizeAsync(Fiona, false, false)).Rows);
        Assert.Equal(2, counts.DueSoon);

        Assert.Equal(SaveCallStatus.Saved, (await _calls.SaveAsync(
            _rathdrum, Aoife.Id, new CallSubmission(Guid.NewGuid(), CallChannel.InPerson, "Pitched", [], []))).Status);

        Assert.Equal("Autumn range launch", Assert.Single(await _home.ReadUpcomingAsync(Aoife.Id)).Due.Campaign?.Name);
        Assert.Equal(
            [(false, VisitDueState.Done), (true, VisitDueState.Open)],
            await _db.VisitDues.OrderBy(due => due.Id).Select(due => ValueTuple.Create(due.IsOneOff, due.State)).ToArrayAsync());
    }

    [Fact]
    public async Task Should_WarnAboutTheCampaign_When_TheDayIsAfterItsDeadline()
    {
        await AddRecurringAsync(_rathdrum, 5, 30);
        await CreateAsync(Entry([Visit(_rathdrum, Aoife)]));
        var schedule = new VisitScheduleStore(_db, _coverage, _clock);

        ScheduleVisitResult late = await schedule.SetDayAsync(_rathdrum, Aoife.Id, null, Oct(19), false);

        Assert.Equal((ScheduleVisitStatus.Late, Oct(16)), (late.Status, late.DueBy));
        Assert.Equal("Autumn range launch", Assert.Single(late.Campaigns!).Name);
        Assert.Equal(
            ScheduleVisitStatus.Saved, (await schedule.SetDayAsync(_rathdrum, Aoife.Id, null, Oct(14), false)).Status);
        _clock.Advance(TimeSpan.FromDays(6));
        TodaysVisit today = Assert.Single((await _home.ReadTodayAsync(Aoife.Id)).Visits);
        Assert.Equal("Autumn range launch", Assert.Single(today.Campaigns).Name);
    }

    [Fact]
    public async Task Should_KeepTheVisit_When_TheVisitPlanChanges()
    {
        await CreateAsync(Entry([Visit(_rathdrum, Aoife)]));
        var plans = new VisitPlanStore(_db, new LocationSetupStore(_db), new VisitDueStore(_db, _clock), _clock);
        VisitPlan none = new(null, null, null), weekly = new(1, null, Oct(5));

        await plans.SetAsync(_rathdrum, weekly, none, Fiona);
        Assert.True(await _db.VisitDues.AnyAsync(due => !due.IsOneOff && due.StartsOn == Oct(5)));
        await plans.SetAsync(_rathdrum, none, weekly, Fiona);

        VisitDue kept = await _db.VisitDues.AsNoTracking().SingleAsync(due => due.IsOneOff);
        Assert.Equal((Oct(5), Oct(16), VisitDueState.Open), (kept.StartsOn, kept.EndsOn, kept.State));
    }

    [Fact]
    public async Task Should_StayMissed_When_ACallFollows()
    {
        await CreateAsync(Entry([Visit(_rathdrum, Aoife)]));
        _clock.Advance(TimeSpan.FromDays(10));
        var digest = new CycleEndStore(_db, _clock);
        EndedVisit ended = Assert.Single((await digest.ReadAsync(Aoife.Id)).Waiting);
        Assert.Equal("Autumn range launch", ended.Campaign?.Name);

        await digest.SettleAsync(
            Aoife.Id,
            [new VisitSettlement(ended.Id, CycleEndDecision.Missed, "Shop was shut")],
            onlyWaiting: false);
        Assert.Equal(SaveCallStatus.Saved, (await _calls.SaveAsync(
            _rathdrum, Aoife.Id, new CallSubmission(Guid.NewGuid(), CallChannel.InPerson, "Pitched", [], []))).Status);

        Assert.Equal(VisitDueState.Missed, (await _db.VisitDues.AsNoTracking().SingleAsync()).State);
    }

    [Fact]
    public async Task Should_CancelTheVisitForGood_When_TheLocationCloses()
    {
        await CreateAsync(Entry([Visit(_rathdrum, Aoife)]) with { StartsOn = Oct(12) });
        await CloseAsync(_rathdrum);

        Assert.Equal(VisitDueState.Cancelled, (await _db.VisitDues.AsNoTracking().SingleAsync()).State);
        Assert.Empty(await PlannedAsync(Aoife));
        Assert.Equal(new CampaignProgress(0, 0, 0, 0, 1), Assert.Single((await _store.ListAsync(null)).Items).Progress);
        Assert.False(Assert.Single((await _store.FindAsync(1))!.Visits).IsCancelledByManager);
    }

    [Fact]
    public async Task Should_ShowHowFarItIs_When_VisitsHaveDifferentStates()
    {
        int id = await CreateAsync(Entry(
            [Visit(_rathdrum, Aoife), Visit(_arklow, Aoife), Visit(_nobodys, Colm, assign: true), Visit(_cobh, Colm)]));
        int accepted = await OutcomeAsync("Accepted");
        await SaveCallAsync(_rathdrum, Aoife, CallChannel.InPerson, accepted);
        VisitDue missed = await DueAsync(_arklow);
        (missed.State, missed.SettledById, missed.MissedReason) = (VisitDueState.Missed, Aoife.Id, "Shop was shut");
        await _db.SaveChangesAsync();
        Assert.Equal(new CancelledVisits(1, 0), await Changes().CancelAsync(id, [(await DueAsync(_cobh)).Id], Fiona));
        await AssignAsync(_rathdrum, Colm, Aoife.Id);
        await AssignAsync(_arklow, Colm, Aoife.Id);
        _clock.Advance(TimeSpan.FromDays(9));

        CampaignDetails details = (await _store.FindAsync(id))!;

        Assert.Equal(Oct(17), details.Today);
        Assert.Equal(new CampaignProgress(3, 1, 1, 1, 1), details.Campaign.Progress);
        Assert.Equal(details.Campaign, Assert.Single((await _store.ListAsync(null)).Items));

        // A visit that is made or missed stays with who did that, also when the location has another rep.
        Assert.Equal(
            [
                (_arklow, "Aoife", VisitDueState.Missed, false, null, "Shop was shut", false),
                (_cobh, "Colm", VisitDueState.Cancelled, false, null, null, true),
                (_nobodys, "Colm", VisitDueState.Open, true, null, null, false),
                (_rathdrum, "Aoife", VisitDueState.Done, false, (int?)accepted, (string?)null, false)
            ],
            details.Visits.OrderBy(v => v.Location.Name).Select(v => (
                v.Location.Id, v.RepName!, v.State, v.IsOverdue, v.OutcomeId, v.MissedReason, v.IsCancelledByManager)));
    }

    [Fact]
    public async Task Should_CompleteBothVisits_When_TheOutcomeCompletesTheCampaigns()
    {
        await AddRecurringAsync(_rathdrum, 5, 11);
        int id = await CreateAsync(Entry([Visit(_rathdrum, Aoife)]));
        int accepted = await OutcomeAsync("Accepted"), closed = await OutcomeAsync("Closed");
        CallCampaign offered = Assert.Single((await _calls.ReadCampaignsAsync(_rathdrum, Aoife.Id, []))!);
        Assert.Equal(("Autumn range launch", Oct(16), false, true),
            (offered.Campaign.Name, offered.EndsOn, offered.IsOverdue, offered.IsWaiting));
        Assert.Equal(
            [(accepted, "Accepted", true), (closed, "Closed", false)],
            offered.Outcomes.Select(outcome => (outcome.Id, outcome.Name, outcome.CompletesVisit)));

        // An outcome is enough for a call. This one leaves the campaign's visit due, but it was a visit all the same.
        int first = await SaveCallAsync(_rathdrum, Aoife, CallChannel.InPerson, closed);
        Assert.Equal([(false, VisitDueState.Done, first), (true, VisitDueState.Open, null)], await StatesAsync());
        Assert.Equal(closed, Assert.Single((await _store.FindAsync(id))!.Visits).OutcomeId);

        CallSubmission submission = Submission(CallChannel.InPerson, accepted);
        SaveCallResult second = await _calls.SaveAsync(_rathdrum, Aoife.Id, submission);
        Assert.Equal([(false, VisitDueState.Done, first), (true, VisitDueState.Done, second.CallId)], await StatesAsync());
        CampaignDetails details = (await _store.FindAsync(id))!;
        Assert.Equal(new CampaignProgress(1, 1, 0, 0, 0), details.Campaign.Progress);
        Assert.Equal(accepted, Assert.Single(details.Visits).OutcomeId);

        // Sending it again after a lost reply finds the same call, although the visit is not waiting any more.
        Assert.Equal(second, await _calls.SaveAsync(_rathdrum, Aoife.Id, submission));
        Assert.Equal(SaveCallStatus.SavedDifferently, (await _calls.SaveAsync(
            _rathdrum, Aoife.Id, submission with { PitchNotes = "Pitched", OutcomeIds = [] })).Status);
        Assert.Empty((await _calls.ReadCampaignsAsync(_rathdrum, Aoife.Id, []))!);
        Assert.False(Assert.Single((await _calls.ReadCampaignsAsync(_rathdrum, Aoife.Id, [accepted]))!).IsWaiting);
        Assert.Equal(
            SaveCallStatus.VisitChanged,
            (await _calls.SaveAsync(_rathdrum, Aoife.Id, Submission(CallChannel.InPerson, accepted))).Status);
        Assert.Equal(2, await _db.Calls.CountAsync());
    }

    [Fact]
    public async Task Should_LeaveEveryVisitDue_When_TheOutcomeIsFromAPhoneCall()
    {
        await AddRecurringAsync(_rathdrum, 5, 11);
        int id = await CreateAsync(Entry([Visit(_rathdrum, Aoife)]));
        int accepted = await OutcomeAsync("Accepted");

        int call = await SaveCallAsync(_rathdrum, Aoife, CallChannel.Phone, accepted);

        Assert.Equal([(false, VisitDueState.Open, null), (true, VisitDueState.Open, null)], await StatesAsync());
        Assert.Equal(accepted, Assert.Single((await _store.FindAsync(id))!.Visits).OutcomeId);

        // It was a visit after all.
        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(call, CallChannel.InPerson, accepted));
        Assert.Equal([(false, VisitDueState.Done, call), (true, VisitDueState.Done, call)], await StatesAsync());
    }

    [Fact]
    public async Task Should_RefuseTheOutcome_When_TheLocationDoesNotWaitForThatVisit()
    {
        int id = await CreateAsync(Entry([Visit(_rathdrum, Aoife), Visit(_cobh, Colm)]));
        int accepted = await OutcomeAsync("Accepted"), closed = await OutcomeAsync("Closed");
        await CreateAsync(Entry([Visit(_rathdrum, Aoife)]) with { Name = "Later", StartsOn = Oct(12) });
        int later = await _db.CampaignOutcomes.Where(outcome => outcome.CampaignId != id).Select(o => o.Id).FirstAsync();
        Assert.Single((await _calls.ReadCampaignsAsync(_rathdrum, Aoife.Id, []))!);
        Assert.Null(await _calls.ReadCampaignsAsync(_rathdrum, Colm.Id, [accepted]));

        // Two for one campaign, one that has not begun, one that does not exist, and one for other locations only.
        await AssertRefusedAsync(_rathdrum, accepted, closed);
        await AssertRefusedAsync(_rathdrum, later);
        await AssertRefusedAsync(_rathdrum, accepted, 999);
        await AssertRefusedAsync(_arklow, accepted);
        Assert.Equal(new CancelledVisits(1, 0), await Changes().CancelAsync(id, [(await DueAsync(_rathdrum)).Id], Fiona));
        await AssertRefusedAsync(_rathdrum, accepted);
        Assert.Equal(0, await _db.Calls.CountAsync());

        async Task AssertRefusedAsync(int shop, params int[] outcomes) => Assert.Equal(
            SaveCallStatus.VisitChanged,
            (await _calls.SaveAsync(shop, Aoife.Id, Submission(CallChannel.InPerson, outcomes))).Status);
    }

    [Fact]
    public async Task Should_CountForWhoeverVisited_When_TheVisitWasASpecialists()
    {
        await SpecialiseAsync(Brian, _wicklow, _sunCo);
        int id = await CreateAsync(Entry([Visit(_rathdrum, Brian)], _sunCo));
        Assert.Equal("Brian", Assert.Single((await _calls.ReadCampaignsAsync(_rathdrum, Aoife.Id, []))!).RoutedTo);
        Assert.Null(Assert.Single((await _calls.ReadCampaignsAsync(_rathdrum, Brian.Id, []))!).RoutedTo);

        await SaveCallAsync(_rathdrum, Aoife, CallChannel.InPerson, await OutcomeAsync("Accepted"));

        CampaignVisit made = Assert.Single((await _store.FindAsync(id))!.Visits);
        Assert.Equal((VisitDueState.Done, "Aoife"), (made.State, made.RepName));
    }

    [Fact]
    public async Task Should_CompleteTheVisit_When_ItWasMarkedAsMissedTooEarly()
    {
        await CreateAsync(Entry([Visit(_rathdrum, Aoife), Visit(_arklow, Aoife)]));
        foreach (int shop in new[] { _rathdrum, _arklow })
        {
            VisitDue missed = await DueAsync(shop);
            (missed.State, missed.MissedReason) = (VisitDueState.Missed, "Shop was shut");
        }

        await _db.SaveChangesAsync();
        int accepted = await OutcomeAsync("Accepted");

        await SaveCallAsync(_rathdrum, Aoife, CallChannel.InPerson, accepted);
        _clock.Advance(TimeSpan.FromDays(9));

        VisitDue made = await _db.VisitDues.AsNoTracking().SingleAsync(due => due.LocationId == _rathdrum);
        Assert.Equal((VisitDueState.Done, null), (made.State, made.MissedReason));
        Assert.Empty((await _calls.ReadCampaignsAsync(_arklow, Aoife.Id, []))!);
    }

    [Fact]
    public async Task Should_KeepWhatIsDone_When_TheOutcomeIsCorrected()
    {
        int id = await CreateAsync(Entry([Visit(_rathdrum, Aoife)]));
        int accepted = await OutcomeAsync("Accepted"), closed = await OutcomeAsync("Closed");
        int without = await SaveCallAsync(_rathdrum, Aoife, CallChannel.InPerson);
        int call = (await _calls.SaveAsync(
            _rathdrum, Aoife.Id, Submission(CallChannel.InPerson, closed) with { PitchNotes = "Pitched" })).CallId!.Value;

        // An outcome can't be added, be a second one, or be all that is taken away.
        Assert.Equal(CorrectCallStatus.AddsSomething, await CorrectAsync(without, CallChannel.InPerson, accepted));
        Assert.Equal(CorrectCallStatus.AddsSomething, await CorrectAsync(call, CallChannel.InPerson, accepted, closed));
        Assert.Equal(CorrectCallStatus.AddsSomething, await CorrectAsync(call, CallChannel.InPerson, 999));
        Assert.Equal(CorrectCallStatus.NothingLeft, await _correct.CorrectAsync(
            _rathdrum, Aoife.Id, call, new CallCorrection(0, CallChannel.InPerson, null, [])));

        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(call, CallChannel.InPerson, accepted));
        Assert.Equal(CorrectCallStatus.Corrected, await CorrectAsync(call, CallChannel.InPerson, accepted));
        Assert.Equal([(true, VisitDueState.Done, call)], await StatesAsync());
        SavedOutcome saved = Assert.Single(await ReadOutcomesAsync(call));
        Assert.Equal((accepted, true, 2), (saved.OutcomeId, saved.CompletedVisit, saved.Choices.Count));

        // The visit stays done, whatever the rep corrects after that.
        await CorrectAsync(call, CallChannel.InPerson, revision: 1, [closed]);
        Assert.Equal([(true, VisitDueState.Done, call)], await StatesAsync());
        Assert.Equal(closed, Assert.Single((await _store.FindAsync(id))!.Visits).OutcomeId);
        Assert.Equal(CorrectCallStatus.Corrected, await _correct.CorrectAsync(
            _rathdrum, Aoife.Id, call, new CallCorrection(2, CallChannel.Phone, "Pitched", [])));
        Assert.Empty(await ReadOutcomesAsync(call));
        Assert.Equal([(true, VisitDueState.Done, call)], await StatesAsync());
        Assert.Null(Assert.Single((await _store.FindAsync(id))!.Visits).OutcomeId);
    }

    [Fact]
    public async Task Should_GiveOpenVisitsMoreTime_When_TheCampaignIsExtended()
    {
        int id = await CreateAsync(Entry([Visit(_rathdrum, Aoife), Visit(_arklow, Aoife), Visit(_cobh, Colm)]));
        VisitDue missed = await DueAsync(_arklow);
        missed.State = VisitDueState.Missed;
        (await DueAsync(_rathdrum)).ScheduledOn = Oct(14);
        (await DueAsync(_cobh)).SetDeadline(Oct(16), Oct(28));
        await _db.SaveChangesAsync();

        Assert.Equal(
            new ExtendCampaignResult(ExtendCampaignStatus.Extended, 2), await Changes().ExtendAsync(id, Oct(16), Oct(23)));

        // Sending it again changes nothing, and the manager has to look again when somebody else extended it.
        Assert.Equal(
            new ExtendCampaignResult(ExtendCampaignStatus.Extended, 2), await Changes().ExtendAsync(id, Oct(16), Oct(23)));
        Assert.Equal(ExtendCampaignStatus.CampaignChanged, (await Changes().ExtendAsync(id, Oct(16), Oct(30))).Status);
        Assert.Equal(Oct(23), (await _store.FindAsync(id))!.Campaign.EndsOn);
        Assert.Equal(
            [
                (_rathdrum, Oct(23), Oct(23), Oct(14)), (_arklow, Oct(16), Oct(16), null),
                (_cobh, Oct(28), Oct(23), (DateOnly?)null)
            ],
            (await _db.VisitDues.AsNoTracking().OrderBy(due => due.LocationId).ToArrayAsync())
            .Select(due => (due.LocationId, due.EndsOn, due.PeriodEndsOn, due.ScheduledOn)));

        Assert.Equal(ExtendCampaignStatus.NotFound, (await Changes().ExtendAsync(id + 1, Oct(23), Oct(30))).Status);
        foreach (DateOnly wrong in new[] { Oct(23), Oct(20), Oct(8).AddYears(1).AddDays(1) })
            Assert.Equal(ExtendCampaignStatus.NotAllowed, (await Changes().ExtendAsync(id, Oct(23), wrong)).Status);
        _clock.Advance(TimeSpan.FromDays(20));
        Assert.Equal(ExtendCampaignStatus.NotAllowed, (await Changes().ExtendAsync(id, Oct(23), Oct(27))).Status);

        await Changes().CancelAsync(id, [(await DueAsync(_rathdrum)).Id, (await DueAsync(_cobh)).Id], Fiona);
        Assert.Equal(ExtendCampaignStatus.CampaignChanged, (await Changes().ExtendAsync(id, Oct(23), Oct(30))).Status);
    }

    [Theory]
    [InlineData(23, nameof(AbsenceDecision.Cover), "Colm")] // While the cover goes on, so does the covering rep's time.
    [InlineData(16, nameof(AbsenceDecision.Keep), "Aoife")] // It ended on Friday 16, so the visit is Aoife's own again.
    public async Task Should_KeepOnlyACoverThatGoesOn_When_TheCampaignIsExtended(
        int lastDayOff, string expected, string expectedRep)
    {
        int id = await CreateAsync(Entry([Visit(_rathdrum, Aoife)]));
        await DecideAsync(lastDayOff, new VisitDecision(AbsenceDecision.Cover, CoveringRep: Colm));
        _clock.Advance(TimeSpan.FromDays(11));

        Assert.Equal(ExtendCampaignStatus.Extended, (await Changes().ExtendAsync(id, Oct(16), Oct(30))).Status);

        Assert.Equal(expected, $"{await _db.AbsenceVisits.Select(visit => visit.Decision).SingleAsync()}");
        Assert.Equal(expectedRep, Assert.Single((await _store.FindAsync(id))!.Visits).RepName);
    }

    [Theory]
    [InlineData(21, 19, nameof(AbsenceDecision.Extend), 21)] // Still later than the campaign's.
    [InlineData(21, 30, nameof(AbsenceDecision.Keep), 30)]
    public async Task Should_DropAnExtensionForAnAbsence_When_TheCampaignGetsALaterDeadline(
        int extendedTo, int campaignTo, string expected, int deadline)
    {
        int id = await CreateAsync(Entry([Visit(_rathdrum, Aoife)]));
        await DecideAsync(16, new VisitDecision(AbsenceDecision.Extend, Oct(extendedTo)));

        Assert.Equal(ExtendCampaignStatus.Extended, (await Changes().ExtendAsync(id, Oct(16), Oct(campaignTo))).Status);

        Assert.Equal(expected, $"{await _db.AbsenceVisits.Select(visit => visit.Decision).SingleAsync()}");
        Assert.Equal(Oct(deadline), (await DueAsync(_rathdrum)).EndsOn);

        // Without the absence, the campaign's deadline is what is left.
        int absence = await _db.PlannedAbsences.Select(a => a.Id).SingleAsync();
        await _decisions.UpdateDeadlinesAsync([(await DueAsync(_rathdrum)).Id], TestContext.Current.CancellationToken);
        Assert.Equal(Oct(deadline), (await DueAsync(_rathdrum)).EndsOn);
        Assert.False(Assert.Single((await _decisions.FindAsync(absence))!.Visits).NeedsDecision);
    }

    [Fact]
    public async Task Should_AskAgain_When_TheNewDeadlineIsInALongerAbsence()
    {
        int id = await CreateAsync(Entry([Visit(_rathdrum, Aoife)]));
        await DecideAsync(16, new VisitDecision(AbsenceDecision.Extend, Oct(20)));
        PlannedAbsence absence = await _db.PlannedAbsences.SingleAsync();
        absence.EndsOn = Oct(27);
        await _db.SaveChangesAsync();

        Assert.Equal(ExtendCampaignStatus.Extended, (await Changes().ExtendAsync(id, Oct(16), Oct(26))).Status);

        AffectedVisit visit = Assert.Single((await _decisions.FindAsync(absence.Id))!.Visits);
        Assert.Equal((null, true, Oct(26)), (visit.Decision, visit.NeedsDecision, visit.EndsOn));
    }

    [Fact]
    public async Task Should_TakeTheVisitFromTheRep_When_AManagerCancelsIt()
    {
        await SpecialiseAsync(Brian, _wicklow, null);
        int id = await CreateAsync(Entry([Visit(_rathdrum, Brian), Visit(_arklow, Aoife), Visit(_cobh, Colm)]));
        int other = await CreateAsync(Entry([Visit(_arklow, Aoife)]));
        await _specialists.EndAsync(await _db.SpecialistAssignments.Select(a => a.Id).SingleAsync(), Fiona);
        Assert.True(await _coverage.IsAssignedAsync(_rathdrum, Brian.Id));
        VisitDue made = await DueAsync(_cobh);
        made.State = VisitDueState.Done;
        await _db.SaveChangesAsync();
        int rathdrum = (await DueAsync(_rathdrum)).Id;
        int others = await _db.VisitDues.Where(due => due.CampaignId == other).Select(due => due.Id).SingleAsync();

        // One that is made and one of another campaign are left alone.
        Assert.Equal(new CancelledVisits(1, 2), await Changes().CancelAsync(id, [rathdrum, made.Id, others], Fiona));
        Assert.Equal(new CancelledVisits(1, 0), await Changes().CancelAsync(id, [rathdrum], Colm.Id));
        Assert.Null(await Changes().CancelAsync(99, [rathdrum], Fiona));

        VisitDue cancelled = await _db.VisitDues.AsNoTracking().SingleAsync(due => due.Id == rathdrum);
        Assert.Equal(
            (VisitDueState.Cancelled, Fiona, _clock.GetUtcNow()),
            (cancelled.State, cancelled.CancelledById, cancelled.CancelledAtUtc));
        Assert.Empty(await PlannedAsync(Brian));
        Assert.Equal([_arklow], await PlannedAsync(Aoife));
        Assert.False(await _coverage.IsAssignedAsync(_rathdrum, Brian.Id));
        Assert.Equal(1, await _db.VisitDues.CountAsync(due => due.State == VisitDueState.Cancelled));
    }

    private CampaignChangeStore Changes() => new(_db, _clock);

    private Task<int> OutcomeAsync(string name) =>
        _db.CampaignOutcomes.Where(outcome => outcome.Name == name).Select(outcome => outcome.Id).FirstAsync();

    private static CallSubmission Submission(CallChannel channel, params int[] outcomes) =>
        new(Guid.NewGuid(), channel, outcomes.Length == 0 ? "Pitched" : null, [], []) { OutcomeIds = outcomes };

    private async Task<int> SaveCallAsync(int shop, StaffMember rep, CallChannel channel, params int[] outcomes)
    {
        SaveCallResult result = await _calls.SaveAsync(shop, rep.Id, Submission(channel, outcomes));
        Assert.Equal(SaveCallStatus.Saved, result.Status);
        return result.CallId!.Value;
    }

    private Task<CorrectCallStatus> CorrectAsync(int call, CallChannel channel, params int[] outcomes) =>
        CorrectAsync(call, channel, revision: 0, outcomes);

    /// <summary>Corrects the channel and outcomes of a call, and nothing else.</summary>
    private async Task<CorrectCallStatus> CorrectAsync(int call, CallChannel channel, int revision, int[] outcomes)
    {
        string? notes = await _db.Calls.Where(c => c.Id == call).Select(c => c.PitchNotes).SingleAsync();
        return await _correct.CorrectAsync(
            _rathdrum, Aoife.Id, call, new CallCorrection(revision, channel, notes, []) { OutcomeIds = outcomes });
    }

    private async Task<IReadOnlyList<SavedOutcome>> ReadOutcomesAsync(int call) =>
        (await new SavedRecordStore(
                _db, _coverage, new RepProductStore(_db, _clock),
                new OrderCutOff(Microsoft.Extensions.Options.Options.Create(new OrderCutOffOptions()), _clock))
            .ReadCallAsync(_rathdrum, Aoife.Id, call))!.Outcomes;

    private async Task<(bool IsOneOff, VisitDueState State, int? CallId)[]> StatesAsync() =>
        [.. (await _db.VisitDues.AsNoTracking().OrderBy(due => due.Id).ToListAsync())
            .Select(due => (due.IsOneOff, due.State, due.CallId))];

    /// <summary>The first campaign's visit at a location.</summary>
    private Task<VisitDue> DueAsync(int shop) => _db.VisitDues.FirstAsync(due => due.LocationId == shop);

    /// <summary>Aoife is off from Friday 9, and Fiona decides about the one visit that this affects.</summary>
    private async Task DecideAsync(int lastDayOff, VisitDecision decision)
    {
        var days = new AbsentDays(Oct(9), Oct(lastDayOff), null);
        Assert.Equal(
            RecordAbsenceStatus.Recorded, (await _absences.RecordAsync(Aoife, days, null, Fiona)).Status);
        int absence = await _db.PlannedAbsences.Select(a => a.Id).SingleAsync();
        AffectedVisit visit = Assert.Single((await _decisions.FindAsync(absence))!.Visits);
        Assert.Equal(
            DecideVisitsStatus.Decided,
            (await _decisions.DecideAsync(absence, days, [visit.Id], decision, false, Fiona)).Status);
    }

    private static DateOnly Oct(int day) => new DateOnly(2026, 10, 1).AddDays(day - 1);

    private static CampaignVisitEntry Visit(int shop, StaffMember rep, bool assign = false) => new(shop, rep, assign);

    private static CampaignEntry Entry(CampaignVisitEntry[] visits, int? brand = null) => new(
        Guid.NewGuid(), "Autumn range launch", Oct(5), Oct(16), "New sun care", 2,
        [("Accepted", true), ("Closed", false)], brand, visits);

    private async Task<int> CreateAsync(CampaignEntry entry)
    {
        CreateCampaignResult result = await _store.CreateAsync(entry, Reps, Fiona);
        Assert.Equal(CreateCampaignStatus.Created, result.Status);
        return result.Id!.Value;
    }

    private Task<CampaignChoices> FindAsync(CampaignFilter filter) => _store.FindLocationsAsync(Fiona, filter, Reps);

    private async Task<int[]> IdsAsync(CampaignFilter filter) =>
        [.. (await FindAsync(filter)).Locations.Select(item => item.Location.Id)];

    private async Task<CampaignLocation> FindAsync(int shop, int? brand) =>
        (await FindAsync(Everywhere with { BrandId = brand })).Locations.Single(item => item.Location.Id == shop);

    private async Task<int[]> PlannedAsync(StaffMember rep) =>
        [.. (await _planner.ReadAsync(rep.Id, null)).Locations.Select(location => location.Location.Id)];

    private TeamVisitStore Overview() => new(
        _db, _coverage, _areas, new LocationSetupStore(_db), _workingDays, _absences, new BusinessCalendar(_clock));

    /// <summary>The manager's overview and the reps' own pages must agree on whose visit it is.</summary>
    private async Task AssertOverviewAgreesAsync()
    {
        foreach (StaffMember rep in new[] { Aoife, Brian, Colm })
        {
            int[] own = await _db.VisitsOf(rep.Id, Oct(8)).Where(due => due.State == VisitDueState.Open)
                .Select(due => due.LocationId).Order().ToArrayAsync();
            TeamVisitDetails? details = await Overview().ReadAsync(Fiona, rep.Id, null, everywhere: true);
            Assert.Equal(own, (details?.DueSoon ?? []).Select(visit => visit.LocationId).Order());
        }
    }

    private async Task<int> SpecialiseAsync(StaffMember rep, int county, int? brand)
    {
        (IReadOnlyList<ScopeGroup> groups, IReadOnlyList<ScopeProblem> problems) = await _specialists.ResolveAsync(
            [new ScopeGroupEntry(null, new PlaceKey(CoverageLevel.County, county), null, brand, [])]);
        Assert.Empty(problems);
        return await _specialists.AssignAsync(rep, groups, Fiona);
    }

    private async Task AddRecurringAsync(int shop, int startsOn, int endsOn)
    {
        _db.VisitDues.Add(new VisitDue
        {
            LocationId = shop, StartsOn = Oct(startsOn), EndsOn = Oct(endsOn), State = VisitDueState.Open
        });
        await _db.SaveChangesAsync();
    }

    private async Task AssignAsync(int shop, StaffMember rep, string? from) => Assert.Equal(
        AssignStatus.Assigned,
        await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, shop), rep, Fiona, [new ExpectedMove(from, 1)]));

    private Task CloseAsync(int shop) =>
        new PermanentClosureStore(_db, _clock).SetAsync(_customer, shop, true, "head-office");
}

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
            new TemporaryClosureStore(_db, _coverage, _clock), products, calendar);
        _planner = new PlannerStore(_db, new LocationSetupStore(_db), _workingDays, calendar);
        _calls = new CallStore(_db, _coverage, products, _clock);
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
        Assert.Equal(new CampaignListItem(id, "Autumn range launch", Oct(5), Oct(16), 3), details.Campaign);
        Assert.Equal(("New sun care", "Range launch"), (details.About.Reason, details.About.ReasonType?.Name));
        Assert.Equal(
            [new CampaignOutcomeSummary("Accepted", true), new CampaignOutcomeSummary("Closed", false)], details.Outcomes);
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
        Assert.Equal(1, Assert.Single((await _store.ListAsync(null)).Items).Visits);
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

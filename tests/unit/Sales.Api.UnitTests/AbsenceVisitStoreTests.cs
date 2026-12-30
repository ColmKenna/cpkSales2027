using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class AbsenceVisitStoreTests : IAsyncLifetime
{
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", null);
    private static readonly VisitDecision Extend = new(AbsenceDecision.Extend);
    private static readonly VisitDecision Keep = new(AbsenceDecision.Keep);
    private static readonly VisitDecision Cover = new(AbsenceDecision.Cover, CoveringRep: Aoife);

    // Thursday.
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 8, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private AbsenceVisitStore _store = null!;
    private PlannedAbsenceStore _absences = null!;
    private VisitScheduleStore _schedule = null!;
    private int _shop;
    private int _second;
    private int _aoifes;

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
        var reps = new RepStore(_db);
        var coverage = new CoverageStore(_db, geography, reps, _clock);
        _shop = await AddShopAsync("Murphy's", Colm);
        _second = await AddShopAsync("Byrne's", Colm);
        _aoifes = await AddShopAsync("Kelly's", Aoife);
        _store = new AbsenceVisitStore(_db, reps, _clock);
        _absences = new PlannedAbsenceStore(_db, reps, new RepWorkingDayStore(_db, reps), _store, _clock);
        _schedule = new VisitScheduleStore(_db, coverage, _clock);

        async Task<int> AddShopAsync(string name, StaffMember rep)
        {
            int shop = (await customers.AddLocationAsync(customer, name, town)).Location!.Id;
            Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
                new PlaceKey(CoverageLevel.Location, shop), rep, "manager", [new ExpectedMove(null, 1)]));
            return shop;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_FindVisitsOnOrDueInTheDaysOff_When_TheyHaveNoOtherDay()
    {
        int planned = await AddVisitAsync(_shop, 1, 31, 13);
        int due = await AddVisitAsync(_second, 1, 14);
        int weekend = await AddVisitAsync(_second, 2, 18);
        await AddVisitAsync(_second, 3, 19);
        await AddVisitAsync(_second, 4, 11);
        await AddVisitAsync(_second, 5, 14, 9);
        await AddVisitAsync(_shop, 5, 14, 9, VisitDueState.Done);
        await AddVisitAsync(_aoifes, 1, 14, 13);

        // Monday to Friday, so that the weekend after it counts too.
        int absence = await RecordAsync(12, 16);
        Assert.Equal(
            [(due, null, true), (weekend, null, true), (planned, Oct(13), true)],
            (await ReadAsync(absence)).Select(visit => (visit.Id, visit.WasScheduledOn, visit.NeedsDecision)));
        Assert.Equal((3, 3), await CountAsync());

        // A visit with another day is taken care of, until that passes too.
        await ScheduleAsync(_shop, null, 10);
        Assert.Equal([due, weekend], (await ReadAsync(absence)).Select(visit => visit.Id));
        _clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal(4, (await ReadAsync(absence)).Length);
        Assert.Null(await _store.FindAsync(absence + 1));
    }

    [Fact]
    public async Task Should_AffectNoVisits_When_TheRepIsOffForPartOfADay()
    {
        await AddVisitAsync(_shop, 1, 13, 13);
        await _absences.RecordAsync(Colm, new AbsentDays(Oct(13), Oct(13), 60), null, "manager");

        Assert.Equal((0, 0), await CountAsync());
        Assert.Null(await _store.FindAsync(1));
    }

    [Fact]
    public async Task Should_DecidePerVisitAndForTheRest_When_TheManagerChooses()
    {
        int first = await AddVisitAsync(_shop, 1, 13), second = await AddVisitAsync(_second, 1, 14);
        int third = await AddVisitAsync(_second, 2, 31, 12);
        int absence = await RecordAsync(12, 14);

        Assert.Equal(new DecideVisitsResult(DecideVisitsStatus.Decided, 1), await DecideAsync(absence, Extend, first));
        Assert.Equal((3, 2), await CountAsync());
        Assert.Equal(
            new DecideVisitsResult(DecideVisitsStatus.Decided, 2, 2),
            await DecideAsync(absence, Cover, true, first, second, third, 999));
        Assert.Equal((3, 0), await CountAsync());
        Assert.Equal(
            [
                (first, AbsenceDecision.Extend, Oct(16), null), (second, AbsenceDecision.Cover, null, "Aoife"),
                (third, AbsenceDecision.Cover, null, "Aoife")
            ],
            (await ReadAsync(absence)).Select(v => (v.Id, v.Decision!.Value, v.ExtendedTo, v.CoveringRepName)));
        Assert.Equal([Oct(16), Oct(14), Oct(31)], await DeadlinesAsync());

        // Another decision takes the extension back.
        await DecideAsync(absence, Extend with { ExtendTo = Oct(25) }, first);
        Assert.Equal(Oct(25), (await DeadlinesAsync())[0]);
        await DecideAsync(absence, Keep, false, first, second, third);
        Assert.Equal([Oct(13), Oct(14), Oct(31)], await DeadlinesAsync());
        Assert.All(await ReadAsync(absence), v => Assert.Equal(
            (AbsenceDecision.Keep, null, null, false), (v.Decision, v.ExtendedTo, v.CoveringRepId, v.NeedsDecision)));
    }

    [Fact]
    public async Task Should_SaveNothing_When_TheDecisionIsNotAllowedOrTheAbsenceChanged()
    {
        int first = await AddVisitAsync(_shop, 1, 13), second = await AddVisitAsync(_second, 1, 31, 12);
        int absence = await RecordAsync(12, 14);

        Assert.Equal(
            "The new due date must be later than the one that the visit has.",
            (await DecideAsync(absence, Extend with { ExtendTo = Oct(20) }, false, first, second)).Problem);
        foreach (StaffMember? rep in new[] { null, Colm })
            Assert.Equal(DecideVisitsStatus.NotAllowed,
                (await DecideAsync(absence, Cover with { CoveringRep = rep }, first)).Status);
        Assert.Equal(DecideVisitsStatus.AbsenceChanged, (await _store.DecideAsync(
            absence, new AbsentDays(Oct(12), Oct(13), null), [first], Keep, false, "manager")).Status);
        Assert.Equal(DecideVisitsStatus.AbsenceChanged, (await DecideAsync(absence + 1, Keep, first)).Status);
        Assert.Equal((2, 2), await CountAsync());
        Assert.Equal([Oct(13), Oct(31)], await DeadlinesAsync());
    }

    [Fact]
    public async Task Should_AskAgain_When_TheAbsenceGrowsPastTheNewDeadline()
    {
        int extended = await AddVisitAsync(_shop, 1, 13), kept = await AddVisitAsync(_second, 1, 14);
        int absence = await RecordAsync(12, 14);
        await DecideAsync(absence, Extend, extended);
        await DecideAsync(absence, Keep, kept);

        Assert.Equal(absence, await RecordAsync(12, 15, extend: true));
        Assert.Equal((2, 0), await CountAsync());
        await RecordAsync(12, 16, extend: true);
        Assert.Equal([extended], (await ReadAsync(absence)).Where(v => v.NeedsDecision).Select(v => v.Id));
        Assert.Equal(extended, Assert.Single(await _absences.ListUndecidedAsync()).Visit.Id);

        // The deadline doesn't move until somebody decides.
        Assert.Equal([Oct(16), Oct(14)], await DeadlinesAsync());
        Assert.Equal(Oct(18), (await ReadAsync(absence))[0].SuggestedExtension);
    }

    [Fact]
    public async Task Should_KeepTheLatestDecision_When_AbsencesBecomeOne()
    {
        int visit = await AddVisitAsync(_shop, 1, 13), other = await AddVisitAsync(_second, 1, 21);
        int first = await RecordAsync(12, 14);
        await DecideAsync(first, Extend with { ExtendTo = Oct(21) }, visit);

        // The extended deadline falls in the next absence.
        int next = await RecordAsync(20, 22);
        Assert.Equal([Oct(21), Oct(21)], (await ReadAsync(next)).Select(v => v.EndsOn));
        Assert.Equal((await ReadAsync(next)).Select(row => new UndecidedVisit(next, Colm.Id, row)),
            await _absences.ListUndecidedAsync());
        _clock.Advance(TimeSpan.FromMinutes(1));
        await DecideAsync(next, Extend, false, visit, other);
        Assert.Equal([Oct(24), Oct(24)], await DeadlinesAsync());
        await DecideAsync(next, Keep, visit);
        Assert.Equal([Oct(21), Oct(24)], await DeadlinesAsync());

        Assert.Equal(first, await RecordAsync(12, 22, extend: true));
        Assert.Equal(
            [(visit, AbsenceDecision.Keep), (other, AbsenceDecision.Extend)],
            (await ReadAsync(first)).Select(v => (v.Id, v.Decision!.Value)));
        Assert.Equal([Oct(13), Oct(24)], await DeadlinesAsync());
    }

    [Fact]
    public async Task Should_UndoTheDecisions_When_TheAbsenceIsRemoved()
    {
        int first = await AddVisitAsync(_shop, 1, 13), second = await AddVisitAsync(_second, 1, 31, 12);
        int absence = await RecordAsync(12, 14);
        await DecideAsync(absence, Extend, false, first, second);
        Assert.Equal([Oct(16), new DateOnly(2026, 11, 3)], await DeadlinesAsync());

        Assert.Equal(EndAbsenceStatus.Removed, await _absences.EndAsync(absence, Days(12, 14), "manager"));

        Assert.Equal([Oct(13), Oct(31)], await DeadlinesAsync());
        Assert.Empty(await _db.AbsenceVisits.ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Should_StayFlaggedForAWhile_When_TheAbsenceEndsUndecided()
    {
        int extended = await AddVisitAsync(_shop, 1, 13), late = await AddVisitAsync(_second, 1, 9);
        await AddVisitAsync(_second, 2, 31, 14);
        int absence = await RecordAsync(8, 14);
        await DecideAsync(absence, Extend, extended);
        _clock.Advance(TimeSpan.FromDays(4));

        // Back on Monday 12 October. The visit on the 14th is not affected any more, and the extension stays.
        Assert.Equal(EndAbsenceStatus.Ended, await _absences.EndAsync(absence, Days(8, 14), "manager"));
        Assert.Equal([late, extended], (await ReadAsync(absence)).Select(visit => visit.Id));
        Assert.Equal((2, 1), await CountAsync());
        Assert.Equal(Oct(20), (await DeadlinesAsync())[0]);

        // It is listed until somebody decides, but no longer than four weeks.
        _clock.Advance(TimeSpan.FromDays(27));
        Assert.Equal((2, 1), await CountAsync());
        await DecideAsync(absence, Keep, late);
        Assert.Empty(await _absences.ListAsync());
        await _db.AbsenceVisits.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        Assert.Equal((1, 1), await CountAsync());
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Empty(await _absences.ListAsync());
        Assert.Empty(await _absences.ListUndecidedAsync());
    }

    [Theory]
    [InlineData(14, 12, 14, 17)]
    [InlineData(9, 12, 14, 21)]
    [InlineData(1, 1, 6, 15)]
    [InlineData(31, 12, 14, 34)]
    public void Should_SuggestADeadlineAfterTheAbsence_When_AVisitIsExtended(int deadline, int first, int last, int expected) =>
        Assert.Equal(Oct(expected), AbsenceRules.SuggestExtension(Oct(deadline), Oct(first), Oct(last), Oct(8)));

    [Theory]
    [InlineData(7, "The new due date can't be in the past.")]
    [InlineData(14, "The new due date must be after the absence.")]
    [InlineData(18, "The new due date must be later than the one that the visit has.")]
    [InlineData(380, "The new due date must be within a year after the absence.")]
    [InlineData(19, null)]
    [InlineData(379, null)]
    public void Should_SayWhatIsWrong_When_ANewDeadlineIsChosen(int day, string? problem) =>
        Assert.Equal(problem, AbsenceRules.FindExtensionProblem(Oct(day), Oct(18), Oct(14), Oct(8)));

    private static DateOnly Oct(int day) => new DateOnly(2026, 10, 1).AddDays(day - 1);

    private static AbsentDays Days(int first, int last) => new(Oct(first), Oct(last), null);

    /// <summary>Records an absence and returns its id.</summary>
    private async Task<int> RecordAsync(int first, int last, bool extend = false)
    {
        RecordAbsenceResult result = await _absences.RecordAsync(
            Colm, Days(first, last), extend ? Days(first, last) : null, "manager");
        Assert.Equal(RecordAbsenceStatus.Recorded, result.Status);
        DateOnly startsOn = Oct(first);
        return await _db.PlannedAbsences.Where(a => a.StartsOn == startsOn).Select(a => a.Id).SingleAsync();
    }

    private Task<DecideVisitsResult> DecideAsync(int absence, VisitDecision decision, int visit) =>
        DecideAsync(absence, decision, false, visit);

    private async Task<DecideVisitsResult> DecideAsync(
        int absence, VisitDecision decision, bool onlyUndecided, params int[] visits) =>
        await _store.DecideAsync(
            absence, (await _store.FindAsync(absence))?.Days ?? Days(1, 1), visits, decision, onlyUndecided, "manager");

    private async Task<AffectedVisit[]> ReadAsync(int absence) => [.. (await _store.FindAsync(absence))!.Visits];

    /// <summary>How many visits the only absence affects, and how many of them need a decision.</summary>
    private async Task<(int, int)> CountAsync()
    {
        RepAbsence absence = Assert.Single(await _absences.ListAsync());
        Assert.Equal(absence.UndecidedVisits, (await _absences.ListUndecidedAsync()).Count);
        return (absence.AffectedVisits, absence.UndecidedVisits);
    }

    private async Task ScheduleAsync(int shop, int? from, int day) => Assert.Equal(
        ScheduleVisitStatus.Saved,
        (await _schedule.SetDayAsync(shop, Colm.Id, from is { } old ? Oct(old) : null, Oct(day), true)).Status);

    private async Task<int> AddVisitAsync(
        int shop, int startsOn, int endsOn, int? day = null, VisitDueState state = VisitDueState.Open)
    {
        var due = new VisitDue
        {
            LocationId = shop, StartsOn = Oct(startsOn), EndsOn = Oct(endsOn), State = state,
            ScheduledOn = day is { } scheduled ? Oct(scheduled) : null
        };
        _db.VisitDues.Add(due);
        await _db.SaveChangesAsync();
        return due.Id;
    }

    /// <summary>Lists the deadlines of the visits, in the order that they were added.</summary>
    private Task<DateOnly[]> DeadlinesAsync() =>
        _db.VisitDues.AsNoTracking().OrderBy(due => due.Id).Select(due => due.EndsOn).ToArrayAsync();
}

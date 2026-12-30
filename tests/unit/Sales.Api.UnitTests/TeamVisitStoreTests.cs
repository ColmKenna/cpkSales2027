using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

/// <summary>
///     Fiona looks after Leinster, where Aoife has two shops. Colm has one in Munster. A third shop in Leinster has no rep.
///     It is Thursday 8 October.
/// </summary>
public sealed class TeamVisitStoreTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Fiona = "manager-fiona";
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", null);
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 8, 9, 0, 0, TimeSpan.Zero));
    private readonly VisitReads _reads = new();
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private ManagedAreaStore _areas = null!;
    private AbsenceVisitStore _decisions = null!;
    private PlannedAbsenceStore _absences = null!;
    private TeamVisitStore _store = null!;
    private int _leinster, _munster, _rathdrum, _arklow, _cobh, _nobodys;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext(_reads);
        var geography = new GeographyStore(_db);
        var reps = new RepStore(_db);
        var workingDays = new RepWorkingDayStore(_db, reps);
        _coverage = new CoverageStore(_db, geography, reps, _clock);
        _areas = new ManagedAreaStore(_db);
        _decisions = new AbsenceVisitStore(_db, reps, _clock);
        _absences = new PlannedAbsenceStore(_db, reps, workingDays, _decisions, _clock);
        _store = new TeamVisitStore(
            _db, _coverage, _areas, new LocationSetupStore(_db), workingDays, _absences, new BusinessCalendar(_clock));
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        (_leinster, int wicklow) = await AddTownAsync("Leinster", "Wicklow", "Rathdrum");
        (_munster, int cork) = await AddTownAsync("Munster", "Cork", "Cobh");
        _rathdrum = await AddShopAsync("Rathdrum shop", wicklow);
        _arklow = await AddShopAsync("Arklow shop", wicklow);
        _nobodys = await AddShopAsync("Nobody's shop", wicklow);
        _cobh = await AddShopAsync("Cobh shop", cork);
        await AssignAsync(_rathdrum, Aoife, null);
        await AssignAsync(_arklow, Aoife, null);
        await AssignAsync(_cobh, Colm, null);
        Assert.True(await _areas.SetAsync(Fiona, [new PlaceKey(CoverageLevel.Region, _leinster)]));

        async Task<(int Region, int Town)> AddTownAsync(string region, string county, string town)
        {
            int regionId = (await geography.AddAsync(region, null, null)).Place!.Id;
            int countyId = (await geography.AddAsync(county, regionId, null)).Place!.Id;
            return (regionId, (await geography.AddAsync(town, regionId, countyId)).Place!.Id);
        }

        async Task<int> AddShopAsync(string name, int town) =>
            (await customers.AddLocationAsync(customer, name, town)).Location!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_CountOneVisitForEachLocation_When_SeveralPeriodsAreOpen()
    {
        await AddAsync(_rathdrum, Sep(7), Sep(20));
        await AddAsync(_rathdrum, Sep(21), Oct(4), scheduledOn: Oct(9));
        await AddAsync(_rathdrum, Oct(5), Oct(18));
        await AddAsync(_arklow, Oct(5), Oct(22));

        // It is due later than in 14 days, it has not begun, and it is on another manager's side.
        await AddAsync(_arklow, Oct(6), Oct(23));
        await AddAsync(_arklow, Oct(9), Oct(20));
        await AddAsync(_cobh, Oct(5), Oct(7));

        TeamVisitOverview read = await _store.SummarizeAsync(Fiona, byRegion: false, everywhere: false);
        Assert.Equal("Leinster", Assert.Single(read.Area).Name);
        Assert.Equal(1, read.Unassigned);
        Assert.Equal([Row(Aoife, overdue: 1, dueSoon: 1)], read.Rows);

        TeamVisitDetails details = await ReadAsync(Aoife.Id);
        OverdueVisit overdue = Assert.Single(details.Overdue);
        Assert.Equal(
            new TeamVisit(_rathdrum, "Rathdrum shop", "Rathdrum", "Wicklow", "Aoife", Sep(20), Oct(9)), overdue.Visit);
        Assert.False(overdue.IsKept);
        Assert.Equal((_arklow, Oct(22)), (details.DueSoon.Single().LocationId, details.DueSoon.Single().EndsOn));
    }

    [Fact]
    public async Task Should_CountEverywhereByRegion_When_TheManagerAsksForThatOrHasNoArea()
    {
        await AddAsync(_nobodys, Sep(21), Oct(4));
        await AddAsync(_cobh, Oct(5), Oct(18));
        TeamVisitCounts leinster = new(null, _leinster, "Leinster", 1, 0, 0, 0, 0, 0);
        TeamVisitCounts munster = new(null, _munster, "Munster", 0, 0, 0, 1, 0, 0);

        Assert.Equal([leinster], (await _store.SummarizeAsync(Fiona, true, everywhere: false)).Rows);
        Assert.Equal([leinster, munster], (await _store.SummarizeAsync(Fiona, true, everywhere: true)).Rows);
        TeamVisitOverview other = await _store.SummarizeAsync("other-manager", true, everywhere: false);
        Assert.Equal([leinster, munster], other.Rows);
        Assert.Empty(other.Area);

        // Nobody has the visit in the shop without a rep, and the reps who have nothing open are listed.
        Assert.Equal(
            [new TeamVisitCounts(null, null, null, 1, 0, 0, 0, 0, 0), Row(Aoife)],
            (await _store.SummarizeAsync(Fiona, false, everywhere: false)).Rows);
        Assert.Equal(_nobodys, Assert.Single((await ReadAsync(null)).Overdue).Visit.LocationId);
        Assert.Equal(
            _nobodys, Assert.Single((await _store.ReadAsync(Fiona, null, _leinster, false))!.Overdue).Visit.LocationId);
        Assert.Null(await _store.ReadAsync(Fiona, "rep-unknown", null, false));
        Assert.Null(await _store.ReadAsync(Fiona, null, 999, false));
    }

    [Fact]
    public async Task Should_ShowWhyAndForHowLong_When_ARepMarksAVisitAsMissed()
    {
        int missed = await AddAsync(_rathdrum, Sep(21), Oct(4)), kept = await AddAsync(_arklow, Sep(21), Oct(4));
        await new CycleEndStore(_db, _clock).SettleAsync(Aoife.Id,
        [
            new VisitSettlement(missed, CycleEndDecision.Missed, "Shop was shut"),
            new VisitSettlement(kept, CycleEndDecision.KeepOverdue)
        ], onlyWaiting: true);

        TeamVisitDetails details = await ReadAsync(Aoife.Id);
        MissedVisit visit = Assert.Single(details.Missed);
        Assert.Equal((_rathdrum, "Aoife", Oct(4), Oct(8), "Shop was shut"),
            (visit.Visit.LocationId, visit.Visit.RepName, visit.Visit.EndsOn, visit.MarkedOn, visit.Reason));
        Assert.True(Assert.Single(details.Overdue).IsKept);
        Assert.Equal([Row(Aoife, overdue: 1, missed: 1)], await CountAsync());

        // It stays with the rep who said so, and goes after four weeks.
        await AssignAsync(_rathdrum, Colm, Aoife.Id);
        _clock.Advance(TimeSpan.FromDays(28));
        Assert.Single((await ReadAsync(Aoife.Id)).Missed);
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Empty((await ReadAsync(Aoife.Id)).Missed);
    }

    [Fact]
    public async Task Should_CountTheVisitForWhoeverMakesIt_When_AManagerDecidesAboutAnAbsence()
    {
        int visit = await AddAsync(_rathdrum, Oct(5), Oct(16), scheduledOn: Oct(13));
        var daysOff = new AbsentDays(Oct(12), Oct(14), null);
        await _absences.RecordAsync(Aoife, daysOff, null, Fiona);
        int absence = await _db.PlannedAbsences.Select(a => a.Id).SingleAsync();

        Assert.Equal([Row(Aoife, toDecide: 1, dueSoon: 1)], await CountAsync());
        VisitToDecide undecided = Assert.Single((await ReadAsync(Aoife.Id)).ToDecide);
        Assert.Equal((absence, _rathdrum, "Aoife"),
            (undecided.AbsenceId, undecided.Visit.LocationId, undecided.Visit.RepName));

        await _decisions.DecideAsync(
            absence, daysOff, [visit], new VisitDecision(AbsenceDecision.Cover, CoveringRep: Colm), false, Fiona);
        Assert.Equal([Row(Colm, dueSoon: 1), Row(Aoife)], await CountAsync());
        await AssertSameAsVisitsOfAsync();

        // The cover ends on the last day of the visit, which is Aoife's again after that.
        _clock.Advance(TimeSpan.FromDays(9));
        Assert.Equal([Row(Aoife, overdue: 1)], await CountAsync());
        await AssertSameAsVisitsOfAsync();
    }

    [Fact]
    public async Task Should_ShowThePendingHandover_When_AVisitWasLeftWithTheEarlierRep()
    {
        int visit = await AddAsync(_rathdrum, Oct(5), Oct(30));
        await _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.LeftWithId, Aoife.Id));
        await AssignAsync(_rathdrum, Colm, Aoife.Id);

        Assert.Equal([Row(Aoife, handovers: 1), Row(Colm)], await CountAsync());
        PendingHandover handover = Assert.Single((await ReadAsync(Aoife.Id)).Handovers);
        Assert.Equal((_rathdrum, "Aoife", "Colm"),
            (handover.Visit.LocationId, handover.Visit.RepName, handover.OwnerName));
        await AssertSameAsVisitsOfAsync();

        await _db.VisitDues.Where(due => due.Id == visit)
            .ExecuteUpdateAsync(due => due.SetProperty(d => d.State, VisitDueState.Done));
        Assert.Empty((await ReadAsync(Aoife.Id)).Handovers);
    }

    [Fact]
    public async Task Should_FindOverDays_When_VisitsAndTravelTakeLongerThanTheWorkingDay()
    {
        // Two visits of 4 hours with 15 minutes of travel each. One Call makes both visits at a location.
        await AddAsync(_rathdrum, Oct(5), Oct(18), Oct(12), minutes: 240);
        await AddAsync(_rathdrum, Sep(21), Oct(4), Oct(12), minutes: 30);
        int second = await AddAsync(_arklow, Oct(5), Oct(18), Oct(12), minutes: 240);
        OverDay over = Assert.Single((await ReadAsync(Aoife.Id)).OverDays);
        Assert.Equal(new OverDay("Aoife", Oct(12), 510, 480, 0), over);

        // A visit outside Fiona's area fills the day too, but a day without any visit there isn't hers.
        await _db.VisitDues.Where(due => due.Id == second)
            .ExecuteUpdateAsync(due => due.SetProperty(d => d.Minutes, (int?)null));
        await AssignAsync(_cobh, Aoife, Colm.Id);
        await AddAsync(_cobh, Oct(5), Oct(18), Oct(12), minutes: 235);
        await AddAsync(_cobh, Oct(6), Oct(18), Oct(13), minutes: 600);
        Assert.Equal([new OverDay("Aoife", Oct(12), 520, 480, 1)], (await ReadAsync(Aoife.Id)).OverDays);
        Assert.Equal(2, (await _store.ReadAsync(Fiona, Aoife.Id, null, everywhere: true))!.OverDays.Count);

        // Part of a day off leaves less, and nothing is planned on a whole one.
        await _absences.RecordAsync(Aoife, new AbsentDays(Oct(12), Oct(12), 60), null, Fiona);
        Assert.Equal(420, Assert.Single((await ReadAsync(Aoife.Id)).OverDays).WorkingDayMinutes);
        await _db.PlannedAbsences.ExecuteUpdateAsync(absence => absence.SetProperty(a => a.MinutesOff, (int?)null));
        Assert.Empty((await ReadAsync(Aoife.Id)).OverDays);
    }

    [Fact]
    public async Task Should_KeepTheSameOverview_When_OtherAreasHaveManyAbsences()
    {
        // Friday off also affects a Sunday deadline, but not the following Monday.
        await AddAsync(_rathdrum, Oct(5), Oct(18));
        await AddAsync(_arklow, Oct(5), Oct(19));
        await _absences.RecordAsync(Aoife, new AbsentDays(Oct(16), Oct(16), null), null, Fiona);
        int[] reads = await MeasureAsync(1);
        int[] repReads = await DetailReadsAsync(Aoife.Id, null);
        int[] regionReads = await DetailReadsAsync(null, _leinster);

        for (int i = 0; i < 20; i++)
        {
            DateOnly day = Oct(12).AddDays(i * 7);
            _db.PlannedAbsences.Add(new PlannedAbsence
            {
                RepId = Colm.Id, StartsOn = day, EndsOn = day,
                ChangedById = Fiona, ChangedAtUtc = _clock.GetUtcNow()
            });
            _db.VisitDues.Add(new VisitDue
            {
                LocationId = _cobh, StartsOn = day, EndsOn = day, State = VisitDueState.Open
            });
        }
        await _db.SaveChangesAsync();
        Assert.Equal(reads, await MeasureAsync(21));
        Assert.Equal(repReads, await DetailReadsAsync(Aoife.Id, null));
        Assert.Equal(regionReads, await DetailReadsAsync(null, _leinster));

        // Even when all 21 absences are visible, their visits come back in the same number of commands.
        _reads.Commands.Clear();
        TeamVisitOverview all = await _store.SummarizeAsync(Fiona, false, everywhere: true);
        Assert.Equal(21, all.Rows.Sum(row => row.ToDecide));
        Assert.Equal(reads.Length, _reads.Commands.Count);

        async Task<int[]> MeasureAsync(int absences)
        {
            _reads.Commands.Clear();
            TeamVisitOverview overview = await _store.SummarizeAsync(Fiona, false, false);
            Assert.Equal(1, overview.Unassigned);
            Assert.Equal([Row(Aoife, toDecide: 1, dueSoon: 2)], overview.Rows);
            Assert.Equal(0, _reads.CountQueries);
            output.WriteLine($"{absences} absences: {_reads.Commands.Count} commands, {_reads.CountQueries} COUNT queries");
            return _reads.ReadCounts();
        }

        async Task<int[]> DetailReadsAsync(string? repId, int? regionId)
        {
            _reads.Commands.Clear();
            TeamVisitDetails details = (await _store.ReadAsync(Fiona, repId, regionId, everywhere: true))!;
            Assert.Equal(_rathdrum, Assert.Single(details.ToDecide).Visit.LocationId);
            return _reads.ReadCounts();
        }
    }

    [Fact]
    public async Task Should_ReadNoExtraRows_When_OtherRepsOrOtherDaysHaveOutsideStops()
    {
        await AddAsync(_rathdrum, Oct(5), Oct(18), Oct(12), 240);
        int[] overview = await ReadsAsync(overview: true);
        int[] region = await ReadsAsync(overview: false);

        await AddAsync(_cobh, Oct(5), Oct(18), Oct(12), 600);
        int otherDay = await AddAsync(_cobh, Oct(6), Oct(18), Oct(13), 600);
        await _db.VisitDues.Where(due => due.Id == otherDay)
            .ExecuteUpdateAsync(setters => setters.SetProperty(due => due.LeftWithId, Aoife.Id));
        await new RepWorkingDayStore(_db, new RepStore(_db)).SetAsync(Colm, new WorkingDay(360, 20));

        Assert.Equal(overview, await ReadsAsync(overview: true));
        Assert.Equal(region, await ReadsAsync(overview: false));

        async Task<int[]> ReadsAsync(bool overview)
        {
            _reads.Commands.Clear();
            if (overview)
                Assert.Equal([Row(Aoife, dueSoon: 1)], await CountAsync());
            else
                Assert.Empty((await _store.ReadAsync(Fiona, null, _leinster, everywhere: true))!.OverDays);
            return _reads.ReadCounts();
        }
    }

    [Fact]
    public async Task Should_ReadOnlyTheSelectedRepsStops_EvenAtTheSameLocation()
    {
        await AddAsync(_rathdrum, Oct(5), Oct(18), Oct(12), 240);
        int[] before = await ReadAoifeAsync();

        int other = await AddAsync(_rathdrum, Sep(21), Oct(4), Oct(12), 600);
        await _db.VisitDues.Where(due => due.Id == other)
            .ExecuteUpdateAsync(setters => setters.SetProperty(due => due.LeftWithId, Colm.Id));
        await AddAsync(_cobh, Oct(5), Oct(18), Oct(12), 300);
        Assert.Equal(before, await ReadAoifeAsync());
        TeamVisitDetails colm = await ReadAsync(Colm.Id);
        Assert.Equal(_rathdrum, Assert.Single(colm.Handovers).Visit.LocationId);
        Assert.Equal([new OverDay("Colm", Oct(12), 930, 480, 0)], colm.OverDays);

        async Task<int[]> ReadAoifeAsync()
        {
            _reads.Commands.Clear();
            TeamVisitDetails details = await ReadAsync(Aoife.Id);
            Assert.Empty(details.Handovers);
            Assert.Empty(details.OverDays);
            Assert.Equal(_rathdrum, Assert.Single(details.DueSoon).LocationId);
            return _reads.ReadCounts();
        }
    }

    [Fact]
    public async Task Should_SkipAbsencesAndCapacity_When_ReadingUnassignedVisits()
    {
        await AddAsync(_rathdrum, Oct(5), Oct(18), Oct(12), 600);
        await AddAsync(_nobodys, Oct(5), Oct(18));
        await _absences.RecordAsync(Aoife, new AbsentDays(Oct(16), Oct(16), null), null, Fiona);

        _reads.Commands.Clear();
        TeamVisitDetails details = await ReadAsync(null);

        Assert.Equal(_nobodys, Assert.Single(details.DueSoon).LocationId);
        Assert.Empty(details.ToDecide);
        Assert.Empty(details.OverDays);
        Assert.DoesNotContain(_reads.Commands, command => command.Sql.Contains("PlannedAbsences") ||
            command.Sql.Contains("LocationVisitPlans") || command.Sql.Contains("WorkingDayMinutes"));
    }

    [Fact]
    public async Task Should_CountTheWholeDayForTheCoveringRep_AndReturnTheDecisionToTheAbsentRep()
    {
        int visit = await AddAsync(_rathdrum, Oct(8), Oct(16));
        var days = new AbsentDays(Oct(12), Oct(16), null);
        await _absences.RecordAsync(Aoife, days, null, Fiona);
        int absence = await _db.PlannedAbsences.Select(a => a.Id).SingleAsync();
        await _decisions.DecideAsync(
            absence, days, [visit], new VisitDecision(AbsenceDecision.Cover, CoveringRep: Colm), false, Fiona);
        await _db.VisitDues.Where(due => due.Id == visit).ExecuteUpdateAsync(setters => setters
            .SetProperty(due => due.ScheduledOn, Oct(12)).SetProperty(due => due.Minutes, 220));
        await AddAsync(_cobh, Oct(5), Oct(18), Oct(12), 240);
        await AddAsync(_cobh, Oct(6), Oct(18), Oct(13), 600);

        OverDay over = new("Colm", Oct(12), 490, 480, 0);
        Assert.Equal([over], (await ReadAsync(Colm.Id)).OverDays);
        Assert.Equal([over], (await _store.ReadAsync(Fiona, null, _leinster, everywhere: true))!.OverDays);
        Assert.Empty((await ReadAsync(Aoife.Id)).OverDays);

        await _db.VisitDues.Where(due => due.Id == visit)
            .ExecuteUpdateAsync(setters => setters.SetProperty(due => due.ScheduledOn, (DateOnly?)null));
        await _absences.RecordAsync(Colm, new AbsentDays(Oct(8), Oct(16), null), null, Fiona);
        Assert.Equal(absence, Assert.Single((await ReadAsync(Aoife.Id)).ToDecide).AbsenceId);
        Assert.Empty((await ReadAsync(Colm.Id)).ToDecide);
        Assert.Equal(_rathdrum, Assert.Single((await ReadAsync(Colm.Id)).DueSoon).LocationId);
    }

    private sealed class VisitReads : DbCommandInterceptor
    {
        public List<(string Sql, int Reads)> Commands { get; } = [];
        public int CountQueries => Commands.Count(command => command.Sql.Contains("COUNT(", StringComparison.OrdinalIgnoreCase));
        public int[] ReadCounts() => [.. Commands.Select(command => command.Reads)];

        public override InterceptionResult DataReaderDisposing(
            DbCommand command, DataReaderDisposingEventData eventData, InterceptionResult result)
        {
            Commands.Add((command.CommandText, eventData.ReadCount));
            return result;
        }
    }

    private static DateOnly Sep(int day) => new(2026, 9, day);

    private static DateOnly Oct(int day) => new(2026, 10, day);

    private static TeamVisitCounts Row(
        StaffMember rep, int overdue = 0, int missed = 0, int toDecide = 0, int dueSoon = 0, int handovers = 0) =>
        new(rep.Id, null, rep.Name, overdue, missed, toDecide, dueSoon, 0, handovers);

    private async Task<IReadOnlyList<TeamVisitCounts>> CountAsync() =>
        (await _store.SummarizeAsync(Fiona, byRegion: false, everywhere: false)).Rows;

    private async Task<TeamVisitDetails> ReadAsync(string? repId) =>
        (await _store.ReadAsync(Fiona, repId, null, everywhere: false))!;

    /// <summary>The overview and the reps' own pages must agree on whose visit it is.</summary>
    private async Task AssertSameAsVisitsOfAsync()
    {
        DateOnly today = new BusinessCalendar(_clock).Today;
        foreach (StaffMember rep in new[] { Aoife, Colm })
        {
            TeamVisitDetails details = (await _store.ReadAsync(Fiona, rep.Id, null, everywhere: true))!;
            int[] own = await _db.VisitsOf(rep.Id, today)
                .Where(due => due.State == VisitDueState.Open)
                .Select(due => due.LocationId)
                .ToArrayAsync();
            Assert.Equal(own.Order(),
                details.Overdue.Select(visit => visit.Visit).Concat(details.DueSoon)
                    .Concat(details.Handovers.Select(visit => visit.Visit))
                    .Select(visit => visit.LocationId).Order());
        }
    }

    private async Task<int> AddAsync(
        int shop, DateOnly startsOn, DateOnly endsOn, DateOnly? scheduledOn = null, int? minutes = null)
    {
        var due = new VisitDue
        {
            LocationId = shop, StartsOn = startsOn, EndsOn = endsOn, State = VisitDueState.Open,
            ScheduledOn = scheduledOn, Minutes = minutes
        };
        _db.VisitDues.Add(due);
        await _db.SaveChangesAsync();
        return due.Id;
    }

    private async Task AssignAsync(int shop, StaffMember rep, string? from) => Assert.Equal(
        AssignStatus.Assigned,
        await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, shop), rep, Fiona, [new ExpectedMove(from, 1)]));
}

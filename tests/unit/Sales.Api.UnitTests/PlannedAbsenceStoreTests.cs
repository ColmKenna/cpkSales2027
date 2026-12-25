using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class PlannedAbsenceStoreTests : IAsyncLifetime
{
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", null);

    // Thursday.
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 8, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private PlannedAbsenceStore _store = null!;
    private AbsenceVisitStore _visits = null!;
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
        _visits = new AbsenceVisitStore(_db, coverage, reps, _clock);
        _store = new PlannedAbsenceStore(
            _db, coverage, reps, new RepWorkingDayStore(_db, reps), _visits, _clock);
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
    public async Task Should_BlockTheDaysAndFreeTheirVisits_When_AnAbsenceIsRecorded()
    {
        await AddVisitAsync(_shop, 13);
        await AddVisitAsync(_shop, 13, startsOn: 2);
        await AddVisitAsync(_second, 14);
        await AddVisitAsync(_second, 15, startsOn: 2);
        await AddVisitAsync(_second, 12, startsOn: 3, VisitDueState.Done);
        await AddVisitAsync(_aoifes, 13);

        RecordAbsenceResult result = await RecordAsync(Days(12, 14));

        // One visit completes both visits due at the first shop.
        Assert.Equal((RecordAbsenceStatus.Recorded, 2), (result.Status, result.VisitsOffTheirDay));
        Assert.Equal([null, null, null, 15, 12, 13], await ScheduledDaysAsync());
        Assert.Equal([new RepAbsence(1, "Colm", Days(12, 14), 3, 3)], await _store.ListAsync());

        foreach (int day in new[] { 12, 14 })
            Assert.Equal("You are off on this day.",
                (await _schedule.SetDayAsync(_shop, Colm.Id, null, Oct(day), true)).Problem);
        Assert.Equal(ScheduleVisitStatus.Saved, (await _schedule.SetDayAsync(_shop, Colm.Id, null, Oct(11), true)).Status);
        Assert.Equal(ScheduleVisitStatus.Saved, (await _schedule.SetDayAsync(_aoifes, Aoife.Id, Oct(13), Oct(14), true)).Status);

        // Sending it twice changes nothing, and other days are a new absence.
        Assert.Equal((RecordAbsenceStatus.Recorded, 0), Summary(await RecordAsync(Days(12, 14))));
        Assert.Equal((RecordAbsenceStatus.Recorded, 1), Summary(await RecordAsync(Days(15, 15))));
        Assert.Equal([Days(12, 14), Days(15, 15)], await ListDaysAsync());
    }

    [Fact]
    public async Task Should_ExtendOnlyAfterTheManagerAgrees_When_AbsencesOverlap()
    {
        await RecordAsync(Days(12, 14));
        await RecordAsync(Days(18, 20));
        await RecordAsync(Days(16, 16, 240));
        await AddVisitAsync(_shop, 21);

        RecordAbsenceResult offer = await RecordAsync(Days(14, 21));
        Assert.Equal(RecordAbsenceStatus.Overlaps, offer.Status);
        Assert.Equal([Days(12, 14), Days(16, 16, 240), Days(18, 20)], offer.Existing!);
        Assert.Equal(Days(12, 21), offer.Extended);
        Assert.Equal(3, (await ListDaysAsync()).Length);

        // It must be what the manager saw.
        Assert.Equal(RecordAbsenceStatus.Overlaps, (await RecordAsync(Days(14, 21), Days(12, 20))).Status);
        Assert.Equal([21], await ScheduledDaysAsync());

        RecordAbsenceResult extended = await RecordAsync(Days(14, 21), Days(12, 21));
        Assert.Equal((RecordAbsenceStatus.Recorded, 1), Summary(extended));
        Assert.Equal(Days(12, 21), extended.Days);
        Assert.Equal((RecordAbsenceStatus.Recorded, 0), Summary(await RecordAsync(Days(14, 21), Days(12, 21))));
        Assert.Equal([Days(12, 21)], await ListDaysAsync());

        // These days are all off already.
        foreach (AbsentDays covered in new[] { Days(13, 15), Days(13, 13, 60) })
        {
            RecordAbsenceResult nothing = await RecordAsync(covered);
            Assert.Equal((RecordAbsenceStatus.Overlaps, null), (nothing.Status, nothing.Extended));
        }
    }

    [Fact]
    public async Task Should_LeaveTheDayOpen_When_TheRepIsOffForPartOfIt()
    {
        await AddVisitAsync(_shop, 13);

        Assert.Equal((RecordAbsenceStatus.Recorded, 0), Summary(await RecordAsync(Days(13, 13, 240))));
        Assert.Equal([13], await ScheduledDaysAsync());
        Assert.Equal(ScheduleVisitStatus.Saved, (await _schedule.SetDayAsync(_shop, Colm.Id, Oct(13), Oct(12), true)).Status);
        Assert.Equal(ScheduleVisitStatus.Saved, (await _schedule.SetDayAsync(_shop, Colm.Id, Oct(12), Oct(13), true)).Status);

        Assert.Equal(Days(13, 13, 120), (await RecordAsync(Days(13, 13, 120))).Extended);
        await RecordAsync(Days(13, 13, 120), Days(13, 13, 120));
        Assert.Equal([Days(13, 13, 120)], await ListDaysAsync());
    }

    [Fact]
    public async Task Should_WorkAgainFromToday_When_AnAbsenceEnds()
    {
        await RecordAsync(Days(5, 9));
        await RecordAsync(Days(12, 14));
        int begun = await IdAsync(5), later = await IdAsync(12);

        Assert.Equal(EndAbsenceStatus.AbsenceChanged, await _store.EndAsync(later, Days(12, 13), "manager"));
        Assert.Equal(EndAbsenceStatus.Removed, await _store.EndAsync(later, Days(12, 14), "manager"));
        Assert.Equal(EndAbsenceStatus.AbsenceChanged, await _store.EndAsync(later, Days(12, 14), "manager"));
        Assert.Equal(EndAbsenceStatus.Ended, await _store.EndAsync(begun, Days(5, 9), "manager"));
        Assert.Equal(EndAbsenceStatus.AbsenceChanged, await _store.EndAsync(begun, Days(5, 7), "manager"));

        // The days that the rep was off stay on record.
        Assert.Empty(await _store.ListAsync());
        Assert.Equal(Oct(7), (await _db.PlannedAbsences.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).EndsOn);
    }

    [Theory]
    [InlineData(14, 12, null, "The last day off can't be before the first.")]
    [InlineData(6, 7, null, "The last day off must be today or later.")]
    [InlineData(12, 400, null, "The last day off must be within a year from today. You can extend the absence later.")]
    [InlineData(-400, 12, null, "The first day off can't be more than a year ago.")]
    [InlineData(12, 13, 60, "Hours off are for part of one day. Leave them empty for several whole days.")]
    [InlineData(12, 12, 50, "Enter the hours off in quarters of an hour, such as 3.75 or 4.")]
    [InlineData(12, 12, 0, "Enter the hours off in quarters of an hour, such as 3.75 or 4.")]
    [InlineData(12, 12, 480, "That is the rep's whole Working Day. Leave the hours empty for a day off.")]
    public async Task Should_SaveNothing_When_TheDaysAreWrong(int first, int last, int? minutes, string problem)
    {
        Assert.Equal(
            new RecordAbsenceResult(RecordAbsenceStatus.NotAllowed, problem), await RecordAsync(Days(first, last, minutes)));
        Assert.Empty(await _store.ListAsync());
    }

    private static DateOnly Oct(int day) => new DateOnly(2026, 10, 1).AddDays(day - 1);

    private static AbsentDays Days(int first, int last, int? minutes = null) => new(Oct(first), Oct(last), minutes);

    private static (RecordAbsenceStatus, int) Summary(RecordAbsenceResult result) =>
        (result.Status, result.VisitsOffTheirDay);

    private Task<RecordAbsenceResult> RecordAsync(AbsentDays days, AbsentDays? extended = null) =>
        _store.RecordAsync(Colm, days, extended, "manager");

    private async Task<AbsentDays[]> ListDaysAsync() => [.. (await _store.ListAsync()).Select(absence => absence.Days)];

    private Task<int> IdAsync(int firstDay)
    {
        DateOnly startsOn = Oct(firstDay);
        return _db.PlannedAbsences.Where(a => a.StartsOn == startsOn).Select(a => a.Id).SingleAsync();
    }

    private async Task AddVisitAsync(int shop, int day, int startsOn = 1, VisitDueState state = VisitDueState.Open)
    {
        _db.VisitDues.Add(new VisitDue
        {
            LocationId = shop, StartsOn = Oct(startsOn), EndsOn = Oct(31), State = state, ScheduledOn = Oct(day)
        });
        await _db.SaveChangesAsync();
    }

    /// <summary>Lists the day in October that each visit due has, in the order that they were added.</summary>
    private async Task<List<int?>> ScheduledDaysAsync() =>
        (await _db.VisitDues.AsNoTracking().OrderBy(due => due.Id).Select(due => due.ScheduledOn).ToListAsync())
        .ConvertAll(day => day?.Day);
}

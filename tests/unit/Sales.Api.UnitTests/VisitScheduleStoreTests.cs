using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class VisitScheduleStoreTests : OrderingTestBase
{
    private const string Colm = "rep-colm";

    // Wednesday.
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
    private VisitScheduleStore _store = null!;
    private TemporaryClosureStore _closures = null!;
    private int _shop;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var geography = new GeographyStore(_db);
        int town = await geography.AddTownAsync("Rathdrum");
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(customer, "Murphy's", town)).Location!.Id;
        var coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, _shop), new StaffMember(Colm, "Colm", null), "manager",
            [new ExpectedMove(null, 1)]));
        _store = new VisitScheduleStore(_db, coverage, _clock);
        _closures = new TemporaryClosureStore(_db, coverage, _clock);
    }

    [Fact]
    public async Task Should_GiveOneDayToAllThatOneCallCompletes_When_TheRepSchedulesALocation()
    {
        await AddVisitsAsync((5, 18, null), (19, 25, null), (26, 31, null));

        // The second visit has begun by then, and the third has not.
        ScheduleVisitResult late = await SetDayAsync(null, 20);
        Assert.Equal(
            new ScheduleVisitResult(ScheduleVisitStatus.Late, "Murphy's", Oct(18)), late with { Campaigns = null });
        Assert.Empty(late.Campaigns!);
        Assert.Equal([null, null, null], await DaysAsync());

        Assert.Equal(ScheduleVisitStatus.Saved, (await SetDayAsync(null, 20, isLateConfirmed: true)).Status);
        Assert.Equal([20, 20, null], await DaysAsync());

        // Sending the same again changes nothing.
        await SetDayAsync(20, 20);
        Assert.Equal([20, 20, null], await DaysAsync());
    }

    [Fact]
    public async Task Should_LeaveALaterVisitWithoutADay_When_TheDayMovesToBeforeItBegins()
    {
        await AddVisitsAsync((5, 18, 20), (19, 25, 20));

        Assert.Equal(ScheduleVisitStatus.Saved, (await SetDayAsync(20, 16)).Status);
        Assert.Equal([16, null], await DaysAsync());

        Assert.Equal(ScheduleVisitStatus.Saved, (await SetDayAsync(16, null)).Status);
        Assert.Equal(ScheduleVisitStatus.Saved, (await SetDayAsync(16, null)).Status);
        Assert.Equal([null, null], await DaysAsync());
    }

    [Fact]
    public async Task Should_KeepWhenTheVisitGotItsDay_When_ItMoves()
    {
        await AddVisitsAsync((5, 18, 15), (19, 25, null));

        ScheduleVisitResult moved = await SetDayAsync(15, 16);
        Assert.Equal(await _db.Locations.Select(l => (int?)l.TownId).SingleAsync(), moved.TownId);
        DateTimeOffset movedAt = _clock.GetUtcNow();
        Assert.Equal([movedAt, null], await SetAtAsync());

        // Sending it again doesn't put the visit behind those that came since.
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(moved, await SetDayAsync(15, 16));
        Assert.Equal([movedAt, null], await SetAtAsync());
        await SetDayAsync(16, 17);
        Assert.Equal([movedAt.AddHours(1), null], await SetAtAsync());

        Task<List<DateTimeOffset?>> SetAtAsync() =>
            _db.VisitDues.AsNoTracking().OrderBy(due => due.EndsOn).Select(due => due.ScheduledAtUtc).ToListAsync();
    }

    [Fact]
    public async Task Should_GiveAnotherDay_When_TheDayPassedWithoutAVisit()
    {
        await AddVisitsAsync((5, 18, 13));

        Assert.Equal(ScheduleVisitStatus.Saved, (await SetDayAsync(null, 14)).Status);
        Assert.Equal([14], await DaysAsync());
    }

    [Theory]
    [InlineData(13, "This day has passed.")]
    [InlineData(15, "The visit is not due yet on this day.")]
    [InlineData(21, "The Location is temporarily closed on this day.")]
    [InlineData(23, "The Location is temporarily closed on this day.")]
    [InlineData(400, "This day is more than a year away.")]
    public async Task Should_RefuseTheDay_When_NoVisitCanBeMadeOnIt(int day, string problem)
    {
        await AddVisitsAsync((16, 25, null));
        await CloseAsync(21, 23);

        Assert.Equal(
            new ScheduleVisitResult(ScheduleVisitStatus.NotAllowed, "Murphy's", Problem: problem),
            await SetDayAsync(null, day, isLateConfirmed: true));
        Assert.Equal([null], await DaysAsync());
        Assert.Equal(ScheduleVisitStatus.Saved, (await SetDayAsync(null, 24)).Status);
    }

    [Fact]
    public async Task Should_NeedAnotherDay_When_TheLocationClosesOnTheScheduledOne()
    {
        await AddVisitsAsync((1, 11, 13), (12, 18, 16), (19, 25, 20));

        await CloseAsync(12, 16);
        Assert.Equal([13, null, 20], await DaysAsync());
    }

    [Fact]
    public async Task Should_ChangeNothing_When_TheVisitIsNoLongerThereOrNotTheReps()
    {
        await AddVisitsAsync((5, 18, 15));

        Assert.Equal(ScheduleVisitStatus.VisitChanged, (await SetDayAsync(17, 16)).Status);
        Assert.Equal(ScheduleVisitStatus.VisitChanged, (await SetDayAsync(null, 16)).Status);
        Assert.Equal(ScheduleVisitStatus.VisitChanged, (await SetDayAsync(17, null)).Status);
        Assert.Equal(ScheduleVisitStatus.NotFound,
            (await _store.SetDayAsync(_shop, "rep-aoife", Oct(15), Oct(16), false)).Status);
        Assert.Equal([15], await DaysAsync());

        await _db.VisitDues.ExecuteUpdateAsync(
            due => due.SetProperty(d => d.State, VisitDueState.Done), TestContext.Current.CancellationToken);
        Assert.Equal(ScheduleVisitStatus.VisitChanged, (await SetDayAsync(15, 16)).Status);
        Assert.Equal([15], await DaysAsync());
    }

    [Fact]
    public async Task Should_KeepTheRepsDuration_When_TheVisitMovesOrIsTakenOff()
    {
        await AddVisitsAsync((5, 18, 20), (19, 25, 20), (26, 31, null));

        Assert.Equal(ScheduleVisitStatus.Saved, (await SetDurationAsync(20, 60)).Status);
        Assert.Equal([60, 60, null], await MinutesAsync());
        await SetDayAsync(20, 21, isLateConfirmed: true);
        await SetDayAsync(21, null);
        Assert.Equal([60, 60, null], await MinutesAsync());

        await SetDayAsync(null, 20, isLateConfirmed: true);
        Assert.Equal(ScheduleVisitStatus.Saved, (await SetDurationAsync(20, null)).Status);
        Assert.Equal([null, null, null], await MinutesAsync());
    }

    [Fact]
    public async Task Should_NotSetTheDuration_When_NoVisitOfTheRepIsStillToBeMadeOnThatDay()
    {
        await AddVisitsAsync((5, 18, 15), (1, 4, 13));

        Assert.Equal(ScheduleVisitStatus.VisitChanged, (await SetDurationAsync(16, 60)).Status);
        Assert.Equal(ScheduleVisitStatus.VisitChanged, (await SetDurationAsync(13, 60)).Status);
        Assert.Equal(ScheduleVisitStatus.NotFound, (await _store.SetDurationAsync(_shop, "rep-aoife", Oct(15), 60)).Status);
        await _db.VisitDues.ExecuteUpdateAsync(
            due => due.SetProperty(d => d.State, VisitDueState.Done), TestContext.Current.CancellationToken);
        Assert.Equal(ScheduleVisitStatus.VisitChanged, (await SetDurationAsync(15, 60)).Status);
        Assert.Equal([null, null], await MinutesAsync());
    }

    [Fact]
    public async Task Should_SetTheMinutesFromATablet_When_TheVisitIsStillToBeMade()
    {
        // The first day has passed by the time that they arrive, and the visit needs another.
        await AddVisitsAsync((5, 18, 13), (19, 25, 13), (26, 31, null));
        int[] ids = await IdsAsync();

        Assert.Empty(await SaveCapturedAsync(60, new(ids[0], null), new(ids[1], null)));
        Assert.Empty(await SaveCapturedAsync(60, new(ids[0], null), new(ids[1], null)));
        Assert.Equal([60, 60, null], await MinutesAsync());

        Assert.Empty(await SaveCapturedAsync(null, new(ids[0], 60), new(ids[1], 60)));
        Assert.Equal([null, null, null], await MinutesAsync());
    }

    [Fact]
    public async Task Should_KeepTheMinutesOfTheWebsite_When_TheTabletDidNotKnowOfThem()
    {
        await AddVisitsAsync((5, 18, 20), (19, 25, 20));
        int[] ids = await IdsAsync();
        await SetDurationAsync(20, 90);

        Assert.Equal(
            [CaptureChange.MinutesChanged], await SaveCapturedAsync(60, new(ids[0], null), new(ids[1], null)));
        Assert.Empty(await SaveCapturedAsync(90, new(ids[0], null), new(ids[1], null)));

        Assert.Equal([90, 90], await MinutesAsync());
    }

    [Fact]
    public async Task Should_LeaveTheMinutes_When_TheVisitIsMadeOrSomeoneElses()
    {
        await AddVisitsAsync((5, 18, 20));
        int[] ids = await IdsAsync();

        Assert.Equal([CaptureChange.VisitSettled],
            await _store.SaveCapturedDurationAsync(_shop, "rep-aoife", 60, [new(ids[0], null)]));
        Assert.Equal([CaptureChange.VisitSettled],
            await _store.SaveCapturedDurationAsync(_shop + 1, Colm, 60, [new(ids[0], null)]));
        await _db.VisitDues.ExecuteUpdateAsync(
            due => due.SetProperty(d => d.State, VisitDueState.Done), TestContext.Current.CancellationToken);
        Assert.Equal([CaptureChange.VisitSettled], await SaveCapturedAsync(60, new SeenDuration(ids[0], null)));

        Assert.Equal([null], await MinutesAsync());
    }

    private Task<CaptureChange[]> SaveCapturedAsync(int? minutes, params SeenDuration[] seen) =>
        _store.SaveCapturedDurationAsync(_shop, Colm, minutes, seen);

    private Task<int[]> IdsAsync() =>
        _db.VisitDues.AsNoTracking().OrderBy(due => due.EndsOn).Select(due => due.Id).ToArrayAsync();

    private static DateOnly Oct(int day) => new DateOnly(2026, 10, 1).AddDays(day - 1);

    private static DateOnly? Oct(int? day) => day is { } known ? Oct(known) : null;

    private Task<ScheduleVisitResult> SetDayAsync(int? from, int? day, bool isLateConfirmed = false) =>
        _store.SetDayAsync(_shop, Colm, Oct(from), Oct(day), isLateConfirmed);

    private Task<ScheduleVisitResult> SetDurationAsync(int day, int? minutes) =>
        _store.SetDurationAsync(_shop, Colm, Oct(day), minutes);

    private Task<List<int?>> MinutesAsync() =>
        _db.VisitDues.AsNoTracking().OrderBy(due => due.EndsOn).Select(due => due.Minutes).ToListAsync();

    private async Task CloseAsync(int first, int last) =>
        Assert.Equal(SetClosureStatus.Saved, (await _closures.SetByRepAsync(
            _shop, Colm, new ClosedDays(Oct(first), Oct(last)), null)).Status);

    private async Task AddVisitsAsync(params (int Starts, int Ends, int? ScheduledOn)[] visits)
    {
        _db.VisitDues.AddRange(visits.Select(visit => new VisitDue
        {
            LocationId = _shop, StartsOn = Oct(visit.Starts), EndsOn = Oct(visit.Ends), State = VisitDueState.Open,
            ScheduledOn = Oct(visit.ScheduledOn)
        }));
        await _db.SaveChangesAsync();
    }

    /// <summary>Lists the day in October that each visit due has, first deadline first.</summary>
    private async Task<List<int?>> DaysAsync() =>
        (await _db.VisitDues.AsNoTracking().OrderBy(due => due.EndsOn).Select(due => due.ScheduledOn).ToListAsync())
        .ConvertAll(day => day?.Day);
}

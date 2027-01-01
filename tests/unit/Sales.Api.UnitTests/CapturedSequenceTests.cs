using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

/// <summary>
///     Colm has three visits today, Thursday 8 October: Byrne's and Daly's in Arklow, and then Murphy's in Rathdrum. At 9:00
///     they sync, and at 10:00 they put them in sequence without a connection. What they do on the website happens at 11:00,
///     and the sequence arrives at 12:00.
/// </summary>
public sealed class CapturedSequenceTests : OrderingTestBase
{
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", null);
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);
    private static readonly DateOnly Today = new(2026, 10, 8);

    private readonly FakeTimeProvider _clock = new(At(9));
    private readonly Guid _snapshot = Guid.NewGuid();
    private int _byrnes, _dalys, _murphys, _keoghs;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var geography = new GeographyStore(_db);
        var coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int arklow = (await geography.AddAsync("Arklow", region, county)).Place!.Id;
        int rathdrum = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _byrnes = await AddAsync("Byrne's", arklow, Today);
        _dalys = await AddAsync("Daly's", arklow, Today);
        _murphys = await AddAsync("Murphy's", rathdrum, Today);
        _keoghs = await AddAsync("Keogh's", arklow, Today.AddDays(1));
        _db.RepSnapshots.Add(new RepSnapshot { Id = _snapshot, RepId = Colm.Id, TakenAtUtc = At(9), LocationIds = [_byrnes] });
        await _db.SaveChangesAsync();
        _clock.SetUtcNow(At(11));

        async Task<int> AddAsync(string name, int town, DateOnly day)
        {
            int shop = (await customers.AddLocationAsync(customer, name, town)).Location!.Id;
            Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
                new PlaceKey(CoverageLevel.Location, shop), Colm, "manager", [new ExpectedMove(null, 1)]));
            _db.VisitDues.Add(new VisitDue
            {
                LocationId = shop, StartsOn = Today.AddDays(-3), EndsOn = Today.AddDays(3), State = VisitDueState.Open,
                ScheduledOn = day, ScheduledAtUtc = At(8)
            });
            return shop;
        }
    }

    [Fact]
    public async Task Should_PutTheDayInSequence_When_ItArrivesTwice()
    {
        Assert.Equal([_byrnes, _dalys, _murphys], await ListAsync());

        Assert.Empty(await SendAsync(_murphys, _dalys, _byrnes));
        Assert.Empty(await SendAsync(_murphys, _dalys, _byrnes));

        Assert.Equal([_murphys, _dalys, _byrnes], await ListAsync());
        Assert.Equal([1, 2, 3], await _db.VisitDues.Where(due => due.ScheduledOn == Today)
            .OrderBy(due => due.SequenceNumber).Select(due => due.SequenceNumber!.Value).ToListAsync());
        Assert.All(
            await _db.VisitDues.AsNoTracking().Where(due => due.ScheduledOn == Today).ToListAsync(),
            due => Assert.Equal(At(10), due.SequencedAtUtc));
    }

    [Fact]
    public async Task Should_KeepTheWebsitesSequence_When_TheRepChoseItLater()
    {
        Assert.Equal(3, (await Schedule().MoveInSequenceAsync(new VisitStop(_byrnes), Colm.Id, Today, null))!.Number);

        Assert.Equal([CaptureChange.SequencedLater], await SendAsync(_murphys, _dalys, _byrnes));
        Assert.Equal([_dalys, _murphys, _byrnes], await ListAsync());

        // One that the rep chose on the tablet after that counts again.
        Assert.Empty(await SendAtAsync(At(11).AddMinutes(30), Today, _murphys, _dalys, _byrnes));
        Assert.Equal([_murphys, _dalys, _byrnes], await ListAsync());
    }

    [Fact]
    public async Task Should_LeaveOutWhatLeftTheDayAndAddWhatCame_When_VisitsMovedInTheMeantime()
    {
        // Daly's leaves the day and comes back, Byrne's leaves it, and Keogh's comes.
        await MoveAsync(_dalys, Today, Today.AddDays(1));
        await MoveAsync(_dalys, Today.AddDays(1), Today);
        await MoveAsync(_byrnes, Today, Today.AddDays(1));
        _clock.Advance(TimeSpan.FromMinutes(1));
        await MoveAsync(_keoghs, Today.AddDays(1), Today);

        Assert.Empty(await SendAsync(_dalys, _byrnes, _murphys));

        Assert.Equal([_murphys, _dalys, _keoghs], await ListAsync());
    }

    [Fact]
    public async Task Should_ChangeNothing_When_TheDayHasPassedOrTheSnapshotIsAnothers()
    {
        Assert.Equal(
            [CaptureChange.DayPassed], await SendAtAsync(At(10), Today.AddDays(-1), _murphys, _dalys, _byrnes));
        Assert.Null(await Store().SaveAsync(
            Aoife.Id, new CapturedSequence(new OfflineCapture(_snapshot, At(10)), Today, [new VisitStop(_murphys)])));
        Assert.Equal([_byrnes, _dalys, _murphys], await ListAsync());
        Assert.False(await _db.VisitDues.AnyAsync(due => due.SequenceNumber != null));

        // The day is over by the time that the tablet has a connection.
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal([CaptureChange.DayPassed], await SendAsync(_murphys, _dalys, _byrnes));
    }

    private static DateTimeOffset At(int hour) => new(2026, 10, 8, hour, 0, 0, TimeSpan.Zero);

    private CapturedSequenceStore Store() => new(_database.CreateContext(), _clock);

    private VisitScheduleStore Schedule()
    {
        OrderingDbContext db = _database.CreateContext();
        return new VisitScheduleStore(db, new CoverageStore(db, new GeographyStore(db), new RepStore(db), _clock), _clock);
    }

    private Task<IReadOnlyList<CaptureChange>> SendAsync(params int[] shops) => SendAtAsync(At(10), Today, shops);

    private async Task<IReadOnlyList<CaptureChange>> SendAtAsync(DateTimeOffset at, DateOnly day, params int[] shops)
    {
        if (_clock.GetUtcNow() < At(12))
            _clock.SetUtcNow(At(12));
        return (await Store().SaveAsync(Colm.Id, new CapturedSequence(
            new OfflineCapture(_snapshot, at), day, [.. shops.Select(shop => new VisitStop(shop))])))!.Changes;
    }

    private async Task MoveAsync(int shop, DateOnly from, DateOnly to) =>
        Assert.Equal(ScheduleVisitStatus.Saved,
            (await Schedule().SetDayAsync(shop, Colm.Id, from, to, isLateConfirmed: true)).Status);

    /// <summary>The Locations as the website's Home lists them.</summary>
    private async Task<IEnumerable<int>> ListAsync() =>
        (await new RepHomeStore(_db, new BusinessCalendar(_clock)).ReadTodayAsync(Colm.Id)).Visits.Select(visit => visit.LocationId);
}

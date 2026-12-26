using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class RepHomeStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";
    private static readonly DateTimeOffset Morning = Utc(12, 24, 9);

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private int _rathdrum;
    private int _arklow;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _rathdrum = await AddLocationAsync("Rathdrum");
        _arklow = await AddLocationAsync("Arklow");
        await new RepStore(_db).SaveAsync(new StaffMember(Colm, "Colm", null));
        await new RepStore(_db).SaveAsync(new StaffMember(Aoife, "Aoife", null));

        async Task<int> AddLocationAsync(string town) => (await customers.AddLocationAsync(
            customer, $"Murphy's {town}", (await geography.AddAsync(town, region, county)).Place!.Id)).Location!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ListCallsAndSeparateOrdersByTime_When_TheyWereRecordedToday()
    {
        // Saved out of order, so that the times decide the order.
        await AddOrderAsync(_arklow, Morning.AddHours(2), LocationOrderState.Accepted);
        Call visit = await AddCallAsync(_rathdrum, Morning.AddHours(3), CallChannel.InPerson);
        await AddCallAsync(_arklow, Morning, CallChannel.Phone);
        LocationOrder pending = await AddOrderAsync(
            _rathdrum, Morning.AddHours(4), LocationOrderState.Pending, visit.Id);
        LocationOrder draft = await AddOrderAsync(_rathdrum, Morning.AddHours(5), LocationOrderState.Draft, visit.Id);

        RepDay day = await ReadAsync(Colm, Morning.AddHours(6));

        Assert.Equal(new DateOnly(2026, 12, 24), day.Date);
        Assert.Equal(
            [(9, "Murphy's Arklow", CallChannel.Phone), (11, "Murphy's Arklow", null),
                (12, "Murphy's Rathdrum", CallChannel.InPerson)],
            day.Activities.Select(activity => (activity.At.Hour, activity.Location, activity.Channel)));
        Assert.Empty(day.Activities[0].Orders);
        Assert.Equal(LocationOrderState.Accepted, Assert.Single(day.Activities[1].Orders).State);
        Assert.Equal(
            [new RecordedOrder(pending.Id, LocationOrderState.Pending), new(draft.Id, LocationOrderState.Draft)],
            day.Activities[2].Orders);
        Assert.Equal(("Murphy Group", "Rathdrum"), (day.Activities[2].Customer, day.Activities[2].Town));
    }

    [Fact]
    public async Task Should_ShowTheStateNow_When_AnOrderMovesOn()
    {
        LocationOrder order = await AddOrderAsync(_rathdrum, Morning, LocationOrderState.Draft);
        order.State = LocationOrderState.Pending;
        await _db.SaveChangesAsync();

        RepDay day = await ReadAsync(Colm, Morning);

        Assert.Equal(LocationOrderState.Pending, Assert.Single(Assert.Single(day.Activities).Orders).State);
    }

    [Fact]
    public async Task Should_LeaveOutOtherRepsAndOtherDays_When_ReadingToday()
    {
        await AddCallAsync(_rathdrum, Morning, CallChannel.InPerson, Aoife);
        await AddOrderAsync(_rathdrum, Morning, LocationOrderState.Draft, repId: Aoife);
        await AddCallAsync(_rathdrum, Morning.AddDays(-1), CallChannel.InPerson);
        await AddOrderAsync(_rathdrum, Morning.AddDays(1), LocationOrderState.Draft);

        Assert.Empty((await ReadAsync(Colm, Morning)).Activities);
    }

    [Fact]
    public async Task Should_ShowAnOrderOnItsOwn_When_ItsCallWasOnAnEarlierDay()
    {
        Call yesterday = await AddCallAsync(_rathdrum, Morning.AddDays(-1), CallChannel.InPerson);
        await AddOrderAsync(_rathdrum, Morning, LocationOrderState.Draft, yesterday.Id);

        RecordedActivity activity = Assert.Single((await ReadAsync(Colm, Morning)).Activities);

        Assert.Null(activity.Channel);
        Assert.Single(activity.Orders);
    }

    [Fact]
    public async Task Should_StartAndEndTheDayAtIrishMidnight_When_ItIsSummer()
    {
        // Irish summer time is an hour ahead, so 1 July runs from 23:00 UTC to 23:00 UTC.
        await AddCallAsync(_rathdrum, Utc(6, 30, 22, 59), CallChannel.Phone);
        await AddCallAsync(_rathdrum, Utc(6, 30, 23), CallChannel.Phone);
        await AddCallAsync(_rathdrum, Utc(7, 1, 22, 59), CallChannel.Phone);
        await AddCallAsync(_rathdrum, Utc(7, 1, 23), CallChannel.Phone);

        RepDay day = await ReadAsync(Colm, Utc(6, 30, 23, 30));

        Assert.Equal(new DateOnly(2026, 7, 1), day.Date);
        Assert.Equal(["00:00", "23:59"], day.Activities.Select(activity => $"{activity.At:HH:mm}"));
    }

    [Fact]
    public async Task Should_ListTodaysVisitsByTownWithTheCallThatMadeThem_When_TheyAreScheduled()
    {
        await AssignAsync(_rathdrum, Colm);
        await AssignAsync(_arklow, Colm);
        Call visit = await AddCallAsync(_rathdrum, Morning, CallChannel.InPerson);
        LocationOrder order = await AddOrderAsync(_rathdrum, Morning, LocationOrderState.Pending, visit.Id);
        LocationOrder phoned = await AddOrderAsync(_rathdrum, Morning.AddHours(1), LocationOrderState.Draft);
        await AddVisitAsync(_rathdrum, -30, -3, 0, visit.Id);
        await AddVisitAsync(_rathdrum, -2, 25, 0, visit.Id);
        await AddVisitAsync(_arklow, -30, -3, 0);
        await AddVisitAsync(_arklow, -2, 25, 1);

        RepDay day = await ReadAsync(Colm, Morning.AddHours(2));

        Assert.Equal(["Arklow", "Rathdrum"], day.Visits.Select(today => today.Town.Name));
        Assert.True(day.Visits[0].Due.IsOverdue);
        Assert.Equal((null, null), (day.Visits[0].MadeAt, day.Visits[0].Activity));
        Assert.Equal((VisitDueState.Done, null), (day.Visits[1].Due.State, day.Visits[1].MadeBy));
        Assert.Equal(visit.Id, day.Visits[1].Activity!.CallId);
        Assert.Equal(order.Id, Assert.Single(day.Visits[1].Activity!.Orders).Id);
        Assert.Equal(phoned.Id, Assert.Single(Assert.Single(day.Activities).Orders).Id);
    }

    [Fact]
    public async Task Should_PutTheVisitAtTheEndOfItsTown_When_ItGotTheDayLast()
    {
        Location rathdrum = await _db.Locations.SingleAsync(l => l.Id == _rathdrum, TestContext.Current.CancellationToken);
        int second = (await new CustomerStore(_db).AddLocationAsync(rathdrum.CustomerId, "Daly's", rathdrum.TownId)).Location!.Id;
        foreach (int location in new[] { _rathdrum, _arklow, second })
        {
            await AssignAsync(location, Colm);
            await AddVisitAsync(location, -2, 25, 0);
        }

        Assert.Equal([_arklow, second, _rathdrum], await VisitsAsync());
        await _db.VisitDues.Where(due => due.LocationId != _rathdrum).ExecuteUpdateAsync(
            due => due.SetProperty(d => d.ScheduledAtUtc, Morning), TestContext.Current.CancellationToken);
        Assert.Equal([_arklow, _rathdrum, second], await VisitsAsync());

        async Task<IEnumerable<int>> VisitsAsync() =>
            (await ReadAsync(Colm, Morning)).Visits.Select(visit => visit.LocationId);
    }

    [Fact]
    public async Task Should_KeepTheRepsSequence_When_VisitsMoveIntoTodayLater()
    {
        Location rathdrum = await _db.Locations.SingleAsync(l => l.Id == _rathdrum, TestContext.Current.CancellationToken);
        await AssignAsync(_rathdrum, Colm);
        await AssignAsync(_arklow, Colm);
        int second = await AddShopAsync("Daly's"), later = await AddShopAsync("Byrne's");
        foreach (int location in new[] { _rathdrum, _arklow, second })
            await AddVisitAsync(location, -2, 25, 0);
        await AddVisitAsync(_rathdrum, -30, -3, 0);
        await AddVisitAsync(later, -2, 25, 1);
        Assert.Equal([_arklow, second, _rathdrum], await VisitsAsync());

        // The rep starts in Rathdrum, and comes back to it at the end.
        Assert.Equal(new SequencedVisit("Murphy's Rathdrum", 1, 3), await MoveAsync(_rathdrum, _arklow));
        Assert.Equal([_rathdrum, _arklow, second], await VisitsAsync());
        Assert.Equal(1, (await MoveAsync(_rathdrum, _arklow))!.Number);
        Assert.Equal(3, (await MoveAsync(_arklow, null))!.Number);
        Assert.Equal([_rathdrum, second, _arklow], await VisitsAsync());

        // A visit that moves in joins the end of its town, also when it was in the sequence before.
        await ScheduleAsync(later, 1, 0);
        Assert.Equal([_rathdrum, second, later, _arklow], await VisitsAsync());
        await ScheduleAsync(_rathdrum, 0, 1);
        await ScheduleAsync(_rathdrum, 1, 0);
        Assert.Equal([second, later, _rathdrum, _arklow], await VisitsAsync());

        // Nothing changes when a visit is not in the day, or the day has passed or belongs to another rep.
        await ScheduleAsync(later, 0, 1);
        Assert.Null(await MoveAsync(later, second));
        Assert.Null(await MoveAsync(_arklow, later));
        Assert.Null(await MoveAsync(_arklow, second, Day(-1)));
        Assert.Null(await MoveAsync(_arklow, second, repId: Aoife));
        Assert.Equal([second, _rathdrum, _arklow], await VisitsAsync());

        async Task<int> AddShopAsync(string name)
        {
            int id = (await new CustomerStore(_db).AddLocationAsync(rathdrum.CustomerId, name, rathdrum.TownId)).Location!.Id;
            await AssignAsync(id, Colm);
            return id;
        }

        async Task<IEnumerable<int>> VisitsAsync() =>
            (await ReadAsync(Colm, Morning)).Visits.Select(visit => visit.LocationId);

        async Task<SequencedVisit?> MoveAsync(int location, int? before, DateOnly? day = null, string repId = Colm)
        {
            await using OrderingDbContext db = _database.CreateContext();
            return await Schedules(db).MoveInSequenceAsync(
                new VisitStop(location), repId, day ?? Day(0), before is { } next ? new VisitStop(next) : null);
        }

        async Task ScheduleAsync(int location, int from, int to)
        {
            await using OrderingDbContext db = _database.CreateContext();
            Assert.Equal(
                ScheduleVisitStatus.Saved,
                (await Schedules(db).SetDayAsync(location, Colm, Day(from), Day(to), isLateConfirmed: true)).Status);
        }

        static VisitScheduleStore Schedules(OrderingDbContext db)
        {
            var clock = new FakeTimeProvider(Morning);
            return new VisitScheduleStore(
                db, new CoverageStore(db, new GeographyStore(db), new RepStore(db), clock), clock);
        }
    }

    [Fact]
    public async Task Should_ShowTheEarlierCall_When_TodaysVisitWasMadeBefore()
    {
        await AssignAsync(_rathdrum, Colm);
        Call yesterday = await AddCallAsync(_rathdrum, Morning.AddDays(-1), CallChannel.InPerson);
        await AddOrderAsync(_rathdrum, Morning, LocationOrderState.Draft, yesterday.Id);
        await AddVisitAsync(_rathdrum, -3, 10, 0, yesterday.Id);

        RepDay day = await ReadAsync(Colm, Morning);

        TodaysVisit visit = Assert.Single(day.Visits);
        Assert.Equal(23, visit.MadeAt!.Value.Day);
        Assert.Single(visit.Activity!.Orders);
        Assert.Empty(day.Activities);
    }

    [Fact]
    public async Task Should_ListALocationOnce_When_ItsVisitsAreOverdueOrDueSoon()
    {
        await AssignAsync(_rathdrum, Colm);
        await AssignAsync(_arklow, Colm);
        await AddVisitAsync(_rathdrum, -30, -3, null);
        await AddVisitAsync(_rathdrum, -2, 14, 2);
        await AddVisitAsync(_arklow, 0, 14, -1);

        UpcomingVisit[] upcoming = await ReadUpcomingAsync();

        Assert.Equal(
            [(_rathdrum, true, Day(2)), (_arklow, false, null)],
            upcoming.Select(visit => (visit.LocationId, visit.Due.IsOverdue, visit.ScheduledOn)));
    }

    [Theory]
    [InlineData(-10, 15, null)]
    [InlineData(1, 14, null)]
    [InlineData(-10, 5, 0)]
    public async Task Should_LeaveOutAVisit_When_ItIsNotDueSoonOrIsForToday(int startsIn, int endsIn, int? scheduledIn)
    {
        await AssignAsync(_rathdrum, Colm);
        await AddVisitAsync(_rathdrum, startsIn, endsIn, scheduledIn);

        Assert.Empty(await ReadUpcomingAsync());
    }

    [Theory]
    [InlineData(3, 29, 23)]
    [InlineData(10, 25, 25)]
    [InlineData(12, 24, 24)]
    public void Should_CoverTheWholeDay_When_TheClocksChange(int month, int day, int hours)
    {
        var date = new DateOnly(2026, month, day);

        Assert.Equal(
            TimeSpan.FromHours(hours), BusinessCalendar.StartOf(date.AddDays(1)) - BusinessCalendar.StartOf(date));
    }

    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 0) =>
        new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    /// <summary>A day counted from the one that <see cref="Morning" /> is on.</summary>
    private static DateOnly Day(int offset) => new DateOnly(2026, 12, 24).AddDays(offset);

    private async Task AssignAsync(int locationId, string repId) =>
        Assert.Equal(AssignStatus.Assigned, await new CoverageStore(
                _db, new GeographyStore(_db), new RepStore(_db), new FakeTimeProvider(Morning))
            .AssignAsync(
                new PlaceKey(CoverageLevel.Location, locationId), new StaffMember(repId, "Colm", null), "manager",
                [new ExpectedMove(null, 1)]));

    private async Task AddVisitAsync(int locationId, int startsIn, int endsIn, int? scheduledIn, int? callId = null)
    {
        _db.VisitDues.Add(new VisitDue
        {
            LocationId = locationId, StartsOn = Day(startsIn), EndsOn = Day(endsIn),
            State = callId is null ? VisitDueState.Open : VisitDueState.Done, CallId = callId,
            ScheduledOn = scheduledIn is { } offset ? Day(offset) : null
        });
        await _db.SaveChangesAsync();
    }

    private async Task<UpcomingVisit[]> ReadUpcomingAsync()
    {
        await using OrderingDbContext db = _database.CreateContext();
        return [.. await new RepHomeStore(db, new BusinessCalendar(new FakeTimeProvider(Morning))).ReadUpcomingAsync(Colm)];
    }

    private async Task<RepDay> ReadAsync(string repId, DateTimeOffset now)
    {
        await using OrderingDbContext db = _database.CreateContext();
        return await new RepHomeStore(db, new BusinessCalendar(new FakeTimeProvider(now))).ReadTodayAsync(repId);
    }

    private async Task<Call> AddCallAsync(
        int locationId, DateTimeOffset at, CallChannel channel, string repId = Colm)
    {
        var call = new Call
        {
            SubmissionId = Guid.NewGuid(),
            LocationId = locationId, RepId = repId, Channel = channel, CapturedAtUtc = at
        };
        _db.Calls.Add(call);
        await _db.SaveChangesAsync();
        return call;
    }

    private async Task<LocationOrder> AddOrderAsync(
        int locationId, DateTimeOffset at, LocationOrderState state, int? callId = null, string repId = Colm)
    {
        var order = new LocationOrder
        {
            LocationId = locationId, RepId = repId, CallId = callId, State = state, CapturedAtUtc = at
        };
        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();
        return order;
    }
}

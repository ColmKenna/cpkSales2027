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

    private async Task<RepDay> ReadAsync(string repId, DateTimeOffset now)
    {
        await using OrderingDbContext db = _database.CreateContext();
        return await new RepHomeStore(db, new BusinessCalendar(new FixedTimeProvider(now))).ReadTodayAsync(repId);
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

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

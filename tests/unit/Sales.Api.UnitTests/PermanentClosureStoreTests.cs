using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class PermanentClosureStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private const string Office = "office";

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private PermanentClosureStore _store = null!;
    private DraftOrderStore _orders = null!;
    private CallStore _calls = null!;
    private int _town;
    private int _customer;
    private int _shop;
    private Guid _plasters;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        _town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        _customer = (await new CustomerStore(_db).AddAsync("Murphy Group"))!.Id;
        _shop = await AddLocationAsync("Murphy's Rathdrum");
        _coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        var place = new PlaceKey(CoverageLevel.Location, _shop);
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            place, new StaffMember(Colm, "Colm", null), "manager", [new ExpectedMove(null, 1)]));
        _plasters = (await new CatalogStore(_db, _clock).TryAddAsync("PLA-1", "Fabric Plasters", 2m)).Item!.Id;
        _store = new PermanentClosureStore(_db, _clock);
        _orders = OrdersOn(_db);
        _calls = new CallStore(_db, _coverage, new RepProductStore(_db, _clock), _clock);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_KeepEveryClosure_When_TheLocationIsClosedAndReopenedAgain()
    {
        Assert.Equal(new PermanentClosureState(null, 0, 0), await _store.FindAsync(_customer, _shop));

        // The times are in Ireland, an hour ahead of UTC in October.
        DateTimeOffset closedAt = new(2026, 10, 1, 10, 0, 0, TimeSpan.FromHours(1));
        Assert.Equal(new PermanentClosureState(closedAt, 0, 0), await SetAsync(true));
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(new PermanentClosureState(closedAt, 0, 0), await SetAsync(true));

        Assert.Equal(new PermanentClosureState(null, 0, 0), await SetAsync(false));
        _clock.Advance(TimeSpan.FromDays(1));
        await SetAsync(false);
        await SetAsync(true);

        List<PermanentClosure> closures =
            await _db.PermanentClosures.AsNoTracking().OrderBy(c => c.Id).ToListAsync();
        DateTimeOffset start = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
        Assert.Equal(
            [(start, (DateTimeOffset?)start.AddDays(1), Office), (start.AddDays(2), null, null)],
            closures.Select(c => (c.ClosedAtUtc, c.ReopenedAtUtc, c.ReopenedById)));
    }

    [Fact]
    public async Task Should_FindNothing_When_TheCustomerHasNoSuchLocation()
    {
        Assert.Null(await _store.FindAsync(_customer + 1, _shop));
        Assert.Null(await _store.SetAsync(_customer + 1, _shop, true, Office));
        Assert.Empty(await _db.PermanentClosures.ToListAsync());
    }

    [Fact]
    public async Task Should_StopNewWorkButKeepSubmittedOrders_When_TheLocationIsClosed()
    {
        int draft = await StartAsync(), pending = await StartAsync();
        ReviewedLine[] reviewed = [new(_plasters, 6, 2m)];
        Assert.Equal(DraftOrderStatus.Done, (await _orders.SubmitAsync(_shop, Colm, pending, reviewed)).Status);
        CallSubmission saved = NewCall();
        Assert.Equal(SaveCallStatus.Saved, (await _calls.SaveAsync(_shop, Colm, saved)).Status);

        PermanentClosureState state = (await SetAsync(true))!;
        Assert.Equal((1, 1), (state.DraftOrders, state.PendingOrders));

        Assert.Equal(SaveCallStatus.LocationClosed, (await _calls.SaveAsync(_shop, Colm, NewCall())).Status);
        Assert.Equal(DraftOrderStatus.Closed, (await TryStartAsync()).Status);
        Assert.Equal(DraftOrderStatus.Closed, (await _orders.ReadAsync(_shop, Colm, null)).Status);
        Assert.Equal(DraftOrderStatus.Closed, (await _orders.SubmitAsync(_shop, Colm, draft, reviewed)).Status);
        Assert.False((await _orders.ReadAsync(_shop, Colm, draft)).Order!.CanEdit);

        // A call that was saved before is not refused when it is sent again.
        Assert.Equal(SaveCallStatus.Saved, (await _calls.SaveAsync(_shop, Colm, saved)).Status);

        // The submitted order can still be changed, and is accepted at its cut-off.
        Assert.True((await _orders.ReadAsync(_shop, Colm, pending)).Order!.CanEdit);
        Assert.Equal(DraftOrderStatus.Done, (await _orders.SetLineAsync(
            new SetLineRequest(_shop, Colm, pending, new OrderEntry(_plasters, 7), LocationOrderState.Pending))).Status);
        _clock.Advance(TimeSpan.FromDays(2));
        await new OrderAcceptanceStore(_db, TestCutOff.At(17, _clock), _clock).AcceptDueAsync();
        Assert.Equal(
            [(draft, LocationOrderState.Draft), (pending, LocationOrderState.Accepted)],
            (await _db.LocationOrders.AsNoTracking().OrderBy(o => o.Id).ToListAsync()).Select(o => (o.Id, o.State)));
    }

    [Fact]
    public async Task Should_LetTheRepDeleteADraft_When_TheLocationIsClosed()
    {
        int draft = await StartAsync();
        await SetAsync(true);

        Assert.Equal(DraftOrderStatus.Done, (await _orders.DeleteAsync(_shop, Colm, draft)).Status);
    }

    [Fact]
    public async Task Should_TakeCallsAndOrdersAgain_When_TheLocationIsReopened()
    {
        int draft = await StartAsync();
        await SetAsync(true);
        await SetAsync(false);

        Assert.Equal(SaveCallStatus.Saved, (await _calls.SaveAsync(_shop, Colm, NewCall())).Status);
        Assert.Equal(
            DraftOrderStatus.Done, (await _orders.SubmitAsync(_shop, Colm, draft, [new(_plasters, 6, 2m)])).Status);
        await StartAsync();
    }

    [Fact]
    public async Task Should_NotSubmit_When_TheLocationIsClosedDuringTheSubmission()
    {
        int draft = await StartAsync();
        bool isFirst = true;
        await using OrderingDbContext db = _database.CreateContext(new BeforeSaveInterceptor(async () =>
        {
            if (isFirst)
            {
                isFirst = false;
                await SetAsync(true);
            }
        }));

        DraftOrderResult result = await OrdersOn(db).SubmitAsync(_shop, Colm, draft, [new(_plasters, 6, 2m)]);

        Assert.Equal(DraftOrderStatus.Closed, result.Status);
        Assert.Equal(LocationOrderState.Draft, (await _db.LocationOrders.AsNoTracking().SingleAsync()).State);
    }

    [Fact]
    public async Task Should_KeepItInTheRepsSearch_When_ItIsClosed()
    {
        await SetAsync(true);
        var temporary = new TemporaryClosureStore(_db, _coverage, _clock);
        var locations = new RepLocationStore(
            _db,
            _coverage,
            new LocationPositionStore(_db, _coverage, _clock),
            temporary,
            new RepProductStore(_db, _clock),
            new ChainStore(_db, _coverage, new RepProductStore(_db, _clock), new BusinessCalendar(_clock)),
            new BusinessCalendar(_clock));

        Assert.True(Assert.Single((await locations.SearchAsync(Colm, "rathdrum", null))!.Items).IsClosed);
        RepLocation hub = (await locations.FindAsync(_shop, Colm))!;
        Assert.Equal(
            (true, new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.FromHours(1))),
            (hub.Location.IsClosed, hub.ClosedAt));

        await SetAsync(false);
        Assert.False(Assert.Single((await locations.SearchAsync(Colm, null, null))!.Items).IsClosed);
        Assert.Null((await locations.FindAsync(_shop, Colm))!.ClosedAt);
    }

    [Fact]
    public async Task Should_LeaveTheTemporaryClosureAsItIs_When_TheLocationIsClosed()
    {
        var temporary = new TemporaryClosureStore(_db, _coverage, _clock);
        var days = new ClosedDays(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 14));
        await temporary.SetByRepAsync(_shop, Colm, days, null);
        await SetAsync(true);

        Assert.Equal(
            SetClosureStatus.LocationClosed, (await temporary.SetByRepAsync(_shop, Colm, null, days)).Status);
        Assert.Equal(SetClosureStatus.LocationClosed,
            (await temporary.SetByHeadOfficeAsync(_customer, _shop, Office, null, days)).Status);

        await SetAsync(false);
        Assert.Equal(days, (await temporary.ReadAsync(_shop, Colm)).Closure!.Days);
    }

    [Fact]
    public async Task Should_LeaveOutItsGaps_When_TheLocationIsClosed()
    {
        await AddLocationAsync("Murphy's Annex");
        var gaps = new LocationGapStore(_db, _coverage);
        Assert.Equal(2, (await gaps.ListAsync(LocationGap.NoProfile, null))!.Items.Count);

        await SetAsync(true);

        LocationGapPage page = (await gaps.ListAsync(LocationGap.NoProfile, null))!;
        Assert.Equal("Murphy's Annex", Assert.Single(page.Items).Location.Name);
        Assert.Equal(1, page.Counts[LocationGap.UnconfirmedPosition]);

        // A closed one without a rep is not listed either.
        int unowned = await AddLocationAsync("Murphy's Kiosk");
        Assert.Equal(2, (await gaps.ListAsync(LocationGap.NoRep, null))!.Counts[LocationGap.NoRep]);
        await _store.SetAsync(_customer, unowned, true, Office);
        Assert.Equal(1, (await gaps.ListAsync(LocationGap.NoRep, null))!.Counts[LocationGap.NoRep]);
    }

    [Fact]
    public async Task Should_KeepItsBranchesButTakeNoNewOnes_When_AMasterLocationIsClosed()
    {
        int branch = await AddLocationAsync("Murphy's Annex"), other = await AddLocationAsync("Murphy's Kiosk");
        var setups = new LocationSetupStore(_db);
        var empty = new LocationSetup(null, [], null);
        LocationSetup linked = empty with { MasterLocationId = _shop };
        Assert.Equal(SetLocationSetupStatus.Saved, await setups.SetAsync(_customer, branch, linked, empty));

        await SetAsync(true);

        LocationOverview overview = (await setups.FindOverviewAsync(_customer, branch, null))!;
        Assert.Equal((_shop, true), (overview.MasterLocation!.Id, overview.MasterLocation.IsClosed));
        Assert.False(Assert.Single((await setups.FindOverviewAsync(_customer, _shop, null))!.Branches).IsClosed);
        Assert.Contains((await setups.FindAsync(_customer, branch))!.Masters, master => master.Id == _shop);
        Assert.DoesNotContain((await setups.FindAsync(_customer, other))!.Masters, master => master.Id == _shop);
        Assert.Equal(
            SetLocationSetupStatus.MasterIsClosed, await setups.SetAsync(_customer, other, linked, empty));

        // The branch can change its other settings and keep it.
        int profile = (await new LocationProfileStore(_db).AddAsync("Rural"))!.Id;
        Assert.Equal(SetLocationSetupStatus.Saved,
            await setups.SetAsync(_customer, branch, linked with { ProfileIds = [profile] }, linked));
    }

    private Task<PermanentClosureState?> SetAsync(bool isClosed) =>
        _store.SetAsync(_customer, _shop, isClosed, Office);

    private async Task<int> AddLocationAsync(string name) =>
        (await new CustomerStore(_db).AddLocationAsync(_customer, name, _town)).Location!.Id;

    private Task<DraftOrderResult> TryStartAsync() =>
        _orders.StartAsync(_shop, Colm, Guid.NewGuid(), new OrderEntry(_plasters, 6));

    private async Task<int> StartAsync()
    {
        DraftOrderResult result = await TryStartAsync();
        Assert.Equal(DraftOrderStatus.Done, result.Status);
        return result.OrderId!.Value;
    }

    private static CallSubmission NewCall() => new(Guid.NewGuid(), CallChannel.Phone, "New range", [], []);

    private DraftOrderStore OrdersOn(OrderingDbContext db) => new(
        db,
        new CoverageStore(db, new GeographyStore(db), new RepStore(db), _clock),
        new RepProductStore(db, _clock),
        TestCutOff.At(17, _clock),
        _clock);
}

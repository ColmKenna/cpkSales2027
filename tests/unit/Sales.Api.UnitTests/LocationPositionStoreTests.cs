using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class LocationPositionStoreTests : OrderingTestBase
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";
    private static readonly GeoPosition Rathdrum = new(52.9329, -6.2244);

    // One thousandth of a degree of latitude is about 111 metres.
    private static readonly GeoPosition Shop = new(52.9339, -6.2244);
    private static readonly GeoPosition NextDoor = new(52.9340, -6.2244);
    private static readonly GeoPosition Arklow = new(52.7941, -6.1649);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero));
    private GeographyStore _geography = null!;
    private CoverageStore _coverage = null!;
    private LocationPositionStore _store = null!;
    private int _town;
    private int _shop;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _geography = new GeographyStore(_db);
        _coverage = new CoverageStore(_db, _geography, new RepStore(_db), _clock);
        _store = new LocationPositionStore(_db, _coverage, _clock);
        _town = await _geography.AddTownAsync("Rathdrum");
        _shop = await AddLocationAsync("Murphy's Rathdrum");
        await AssignAsync(_shop, Colm);
    }

    [Fact]
    public async Task Should_ReadOnlyTwoRowsPerLocation_When_PositionHistoryGrows()
    {
        int other = await AddLocationAsync("Other");
        DateTimeOffset now = _clock.GetUtcNow();
        var reads = new PositionReads();
        await using OrderingDbContext db = _database.CreateContext(reads);
        var store = new LocationPositionStore(db, _coverage, _clock);
        LocationPosition oldest = Position(_shop, Colm, now);
        _db.LocationPositions.AddRange(
            oldest, Position(_shop, null, now), Position(other, null, now), Position(other, null, now.AddHours(-1)));
        await _db.SaveChangesAsync();
        var first = await store.ReadLatestAsync([_shop, other], Colm);
        Assert.Equal(2, first.Count);
        int initialReads = Assert.Single(reads.Counts);

        LocationPosition tied = Position(_shop, Colm, now);
        _db.LocationPositions.AddRange(tied, Position(_shop, null, now.AddHours(1)),
            Position(_shop, Colm, now.AddHours(2), reverted: true), Position(other, null, now.AddHours(-2)));
        await _db.SaveChangesAsync();
        reads.Counts.Clear();
        var latest = await store.ReadLatestAsync([_shop, other], Colm);
        Assert.Equal(initialReads, Assert.Single(reads.Counts));
        Assert.Equal([tied.Id, oldest.Id], latest[_shop].Select(p => p.Id));
        Assert.All(latest[_shop], p => Assert.Null(p.RepName));
        Assert.Equal(first[other], latest[other]);

        LocationPosition Position(int location, string? rep, DateTimeOffset captured, bool reverted = false) => new()
        {
            LocationId = location, Latitude = Shop.Latitude, Longitude = Shop.Longitude, RepId = rep,
            CapturedAtUtc = captured, RevertedAtUtc = reverted ? now.AddHours(3) : null
        };
    }

    private sealed class PositionReads : DbCommandInterceptor
    {
        public List<int> Counts { get; } = [];

        public override InterceptionResult DataReaderDisposing(
            DbCommand command, DataReaderDisposingEventData eventData, InterceptionResult result)
        {
            Counts.Add(eventData.ReadCount);
            return result;
        }
    }

    [Fact]
    public async Task Should_KeepThePreviousPosition_When_AnotherIsTaken()
    {
        await _geography.SetTownPositionAsync(_town, Rathdrum);
        Assert.Empty(await _store.ReadAsync(_shop, Colm));

        Assert.Null((await CaptureAsync(Shop, accuracy: 12.5))!.Far);
        _clock.Advance(TimeSpan.FromDays(1));
        await AssignAsync(_shop, Aoife);
        Assert.Null((await CaptureAsync(NextDoor, Aoife))!.Far);

        IReadOnlyList<RepPosition> positions = await _store.ReadAsync(_shop, Aoife);
        Assert.Equal([NextDoor, Shop], positions.Select(p => new GeoPosition(p.Latitude, p.Longitude)));
        Assert.Equal([null, "Colm"], positions.Select(p => p.RepName));
        Assert.Equal(12.5, positions[1].AccuracyMetres);
        Assert.Equal("1 10:00 +01:00", $"{positions[1].CapturedAt:d HH:mm zzz}"[^14..]);
    }

    [Theory]
    [InlineData(0.0179, false)]
    [InlineData(-0.0179, false)]
    [InlineData(0.0181, true)]
    [InlineData(-0.0181, true)]
    public async Task Should_AskFirst_When_TheReadingIsMoreThan2KmFromTheTown(double degreesNorth, bool asks)
    {
        await _geography.SetTownPositionAsync(_town, Rathdrum);
        GeoPosition reading = Rathdrum with { Latitude = Rathdrum.Latitude + degreesNorth };

        FarReading? far = (await CaptureAsync(reading))!.Far;

        Assert.Equal(asks, far is not null);
        Assert.Equal(asks ? 0 : 1, (await _store.ReadAsync(_shop, Colm)).Count);
        if (far is null)
            return;

        Assert.Equal("Rathdrum", far.Town);
        Assert.Equal(2.013, far.DistanceKm, 0.001);
        Assert.Null((await CaptureAsync(reading, isConfirmed: true))!.Far);
        Assert.Single(await _store.ReadAsync(_shop, Colm));
    }

    [Fact]
    public async Task Should_MeasureFromTheSavedPosition_When_TheTownHasNone()
    {
        Assert.Null((await CaptureAsync(Shop))!.Far);

        FarReading far = (await CaptureAsync(Arklow))!.Far!;

        Assert.Null(far.Town);
        Assert.Equal(16.1, far.DistanceKm, 0.1);
        Assert.Equal(Shop.Latitude, Assert.Single(await _store.ReadAsync(_shop, Colm)).Latitude);

        // The town's own position wins once there is one, and the check stops when it is taken away.
        await _geography.SetTownPositionAsync(_town, Arklow);
        Assert.Null((await CaptureAsync(Arklow))!.Far);
        Assert.Null((await _geography.SetTownPositionAsync(_town, null))!.Position);
        Assert.Null((await CaptureAsync(Shop))!.Far?.Town);
    }

    [Fact]
    public async Task Should_GoBackOnePositionAtATime_When_Reverting()
    {
        await CaptureAsync(Shop);
        await CaptureAsync(NextDoor);
        IReadOnlyList<RepPosition> positions = await _store.ReadAsync(_shop, Colm);
        (int latest, int first) = (positions[0].Id, positions[1].Id);

        Assert.Equal(RevertPositionStatus.PositionChanged, await _store.RevertAsync(_shop, Colm, first));
        Assert.Equal(RevertPositionStatus.Reverted, await _store.RevertAsync(_shop, Colm, latest));
        Assert.Equal(first, Assert.Single(await _store.ReadAsync(_shop, Colm)).Id);

        // Sending it again does not go back a second time.
        Assert.Equal(RevertPositionStatus.Reverted, await _store.RevertAsync(_shop, Colm, latest));
        Assert.Single(await _store.ReadAsync(_shop, Colm));

        Assert.Equal(RevertPositionStatus.Reverted, await _store.RevertAsync(_shop, Colm, first));
        Assert.Empty(await _store.ReadAsync(_shop, Colm));
        Assert.Equal(2, await _db.LocationPositions.CountAsync());
    }

    [Fact]
    public async Task Should_SaveOnce_When_TheSameReadingIsSentAgain()
    {
        await CaptureAsync(Shop);
        Assert.Null((await CaptureAsync(Shop))!.Far);

        Assert.Single(await _store.ReadAsync(_shop, Colm));
    }

    [Fact]
    public async Task Should_UseTheReadingThatWasTakenLast_When_ATabletSendsAnEarlierOneLater()
    {
        RepSnapshot snapshot = await AddSnapshotAsync();
        var captured = new OfflineCapture(snapshot.Id, _clock.GetUtcNow().AddHours(1));
        _clock.Advance(TimeSpan.FromHours(2));
        await CaptureAsync(NextDoor);
        _clock.Advance(TimeSpan.FromHours(1));
        var submission = Guid.NewGuid();

        CaptureOfflineResult sent = await SendAsync(new PositionReading(Shop, 10));

        Assert.Equal(CaptureOfflineStatus.Saved, sent.Status);
        Assert.Equal([CaptureChange.PositionReplaced], sent.Saved!.Changes);
        Assert.Equal(sent.Saved.Id, (await SendAsync(new PositionReading(Shop, 10))).Saved!.Id);
        Assert.Equal(CaptureOfflineStatus.SavedDifferently, (await SendAsync(new PositionReading(Arklow, 10))).Status);
        Assert.Equal(
            [NextDoor, Shop],
            (await _store.ReadAsync(_shop, Colm)).Select(p => new GeoPosition(p.Latitude, p.Longitude)));
        Assert.Equal(NextDoor.Latitude, (await _store.ReadLatestAsync([_shop], Colm))[_shop].First().Latitude);

        Task<CaptureOfflineResult> SendAsync(PositionReading reading) =>
            _store.CaptureOfflineAsync(_shop, Colm, submission, reading, captured);
    }

    [Theory]
    [InlineData(Colm, false)]
    [InlineData(Aoife, true)]
    public async Task Should_TakeBackTheWrongPosition_When_SomeoneTookAnotherBeforeTheTabletSentIt(string next, bool isReported)
    {
        await AssignAsync(await AddLocationAsync("Other"), Aoife);
        await CaptureAsync(Shop);
        await CaptureAsync(Arklow, isConfirmed: true);
        int wrong = (await _store.ReadAsync(_shop, Colm))[0].Id;
        RepSnapshot snapshot = await AddSnapshotAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        _db.LocationPositions.Add(new LocationPosition
        {
            LocationId = _shop, Latitude = NextDoor.Latitude, Longitude = NextDoor.Longitude, AccuracyMetres = 10,
            RepId = next, CapturedAtUtc = _clock.GetUtcNow()
        });
        await _db.SaveChangesAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        var captured = new OfflineCapture(snapshot.Id, snapshot.TakenAtUtc.AddMinutes(5));

        SavedCapture? sent = await _store.RevertOfflineAsync(_shop, Colm, wrong, captured);
        SavedCapture? again = await _store.RevertOfflineAsync(_shop, Colm, wrong, captured);

        Assert.Equal(isReported ? [CaptureChange.PositionReplaced] : [], sent!.Changes);
        Assert.Equal(sent.Changes, again!.Changes);
        Assert.Equal(
            [NextDoor, Shop],
            (await _store.ReadAsync(_shop, Colm)).Select(p => new GeoPosition(p.Latitude, p.Longitude)));
        Assert.Equal(
            captured.At, (await _db.LocationPositions.AsNoTracking().SingleAsync(p => p.Id == wrong)).RevertedAtUtc);
    }

    [Fact]
    public async Task Should_RefuseToTakeItBack_When_TheLocationNeverHadThePosition()
    {
        int other = await AddLocationAsync("Other");
        await CaptureAsync(Shop);
        int position = (await _store.ReadAsync(_shop, Colm))[0].Id;
        RepSnapshot snapshot = await AddSnapshotAsync(other);
        var captured = new OfflineCapture(snapshot.Id, snapshot.TakenAtUtc);

        Assert.Null(await _store.RevertOfflineAsync(other, Colm, position, captured));
        Assert.Null(await _store.RevertOfflineAsync(_shop, Colm, position, captured with { SnapshotId = Guid.NewGuid() }));
        Assert.Single(await _store.ReadAsync(_shop, Colm));
    }

    [Fact]
    public async Task Should_PreferTheTabletsReading_When_HeadOfficeEnteredAPositionSince()
    {
        RepSnapshot snapshot = await AddSnapshotAsync();
        _clock.Advance(TimeSpan.FromHours(1));
        int customer = await _db.Locations.Where(l => l.Id == _shop).Select(l => l.CustomerId).SingleAsync();
        await _store.EnterMissingAsync(customer, _shop, NextDoor, isConfirmed: true, "office");

        CaptureOfflineResult sent = await _store.CaptureOfflineAsync(
            _shop, Colm, Guid.NewGuid(), new PositionReading(Shop, 10),
            new OfflineCapture(snapshot.Id, snapshot.TakenAtUtc));

        Assert.Empty(sent.Saved!.Changes);
        Assert.Equal(Shop.Latitude, (await _store.ReadAsync(_shop, Colm))[0].Latitude);
    }

    [Fact]
    public async Task Should_KeepThePositionAsItIs_When_TheLocationIsClosedForGood()
    {
        await CaptureAsync(Shop);
        await CaptureAsync(NextDoor);
        IReadOnlyList<RepPosition> positions = await _store.ReadAsync(_shop, Colm);
        int customer = await _db.Locations.Where(l => l.Id == _shop).Select(l => l.CustomerId).SingleAsync();
        var closures = new PermanentClosureStore(_db, _clock);
        await closures.SetAsync(customer, _shop, true, "office");

        // A far reading is refused at once, instead of asking about it first.
        Assert.Equal(new CapturePositionResult(null, IsClosed: true), await CaptureAsync(Arklow));
        Assert.Equal(new CapturePositionResult(null, IsClosed: true), await CaptureAsync(Shop, isConfirmed: true));
        Assert.Equal(
            RevertPositionStatus.LocationClosed, await _store.RevertAsync(_shop, Colm, positions[0].Id));
        Assert.Equal(positions, await _store.ReadAsync(_shop, Colm));

        // One that was saved before the closing is not refused when it is sent again.
        Assert.Equal(new CapturePositionResult(null), await CaptureAsync(NextDoor));

        await closures.SetAsync(customer, _shop, false, "office");
        Assert.Equal(
            RevertPositionStatus.Reverted, await _store.RevertAsync(_shop, Colm, positions[0].Id));
        Assert.Equal(new CapturePositionResult(null), await CaptureAsync(NextDoor));
    }

    [Fact]
    public async Task Should_ChangeNothing_When_TheLocationIsNotTheRepsNow()
    {
        await CaptureAsync(Shop);
        int position = Assert.Single(await _store.ReadAsync(_shop, Colm)).Id;
        int other = await AddLocationAsync("Byrne's");
        await AssignAsync(other, Colm);
        Assert.Equal(RevertPositionStatus.NotFound, await _store.RevertAsync(other, Colm, position));

        await AssignAsync(_shop, Aoife);

        Assert.Null(await CaptureAsync(NextDoor));
        Assert.Equal(RevertPositionStatus.NotFound, await _store.RevertAsync(_shop, Colm, position));
        Assert.Equal(position, Assert.Single(await _store.ReadAsync(_shop, Aoife)).Id);
        Assert.Null(await _geography.SetTownPositionAsync(int.MaxValue, Rathdrum));
    }

    [Fact]
    public async Task Should_EnterAPositionOnlyWhereThereIsNone_When_HeadOfficeReadsItFromAMap()
    {
        int customer = await _db.Locations.Where(l => l.Id == _shop).Select(l => l.CustomerId).SingleAsync();
        await _geography.SetTownPositionAsync(_town, Rathdrum);

        EnterPositionResult far = await EnterAsync(Arklow);
        Assert.Equal(EnterPositionStatus.Far, far.Status);
        Assert.Equal("Rathdrum", far.Far!.Town);
        Assert.Empty(await _store.ReadAsync(_shop, Colm));

        Assert.Equal(EnterPositionStatus.Saved, (await EnterAsync(Arklow, isConfirmed: true)).Status);
        Assert.Equal(EnterPositionStatus.Saved, (await EnterAsync(Arklow)).Status);
        Assert.Equal(EnterPositionStatus.HasPosition, (await EnterAsync(Shop)).Status);
        RepPosition entered = Assert.Single(await _store.ReadAsync(_shop, Colm));
        Assert.Equal(Arklow, new GeoPosition(entered.Latitude, entered.Longitude));
        Assert.Equal((null, null), (entered.AccuracyMetres, entered.RepName));

        // The rep's own reading on site takes its place, and Head Office can't replace that.
        Assert.Null((await CaptureAsync(Shop))!.Far);
        Assert.Equal(2, (await _store.ReadAsync(_shop, Colm)).Count);
        Assert.Equal(EnterPositionStatus.HasPosition, (await EnterAsync(NextDoor)).Status);
        Assert.Equal(EnterPositionStatus.NotFound,
            (await _store.EnterMissingAsync(customer + 1, _shop, Shop, false, "office")).Status);

        Task<EnterPositionResult> EnterAsync(GeoPosition position, bool isConfirmed = false) =>
            _store.EnterMissingAsync(customer, _shop, position, isConfirmed, "office");
    }

    [Fact]
    public void Should_MeasureTheSameBothWays_When_PositionsAreFarApart()
    {
        // Dublin to London is about 464 km, and the other side of the earth is half its circumference.
        var dublin = new GeoPosition(53.3498, -6.2603);
        var london = new GeoPosition(51.5074, -0.1278);
        Assert.Equal(464, dublin.DistanceKmTo(london), 2.0);
        Assert.Equal(dublin.DistanceKmTo(london), london.DistanceKmTo(dublin), 0.000001);
        Assert.Equal(0, dublin.DistanceKmTo(dublin));
        Assert.Equal(20015, new GeoPosition(0, 0).DistanceKmTo(new GeoPosition(0, 180)), 1.0);
    }

    private Task<CapturePositionResult?> CaptureAsync(
        GeoPosition position, string repId = Colm, double accuracy = 10, bool isConfirmed = false) =>
        _store.CaptureAsync(_shop, repId, new PositionReading(position, accuracy), isConfirmed);

    private async Task<RepSnapshot> AddSnapshotAsync(params int[] others)
    {
        var snapshot = new RepSnapshot
        {
            Id = Guid.NewGuid(), RepId = Colm, TakenAtUtc = _clock.GetUtcNow(), LocationIds = [_shop, .. others]
        };
        _db.RepSnapshots.Add(snapshot);
        await _db.SaveChangesAsync();
        return snapshot;
    }

    private async Task<int> AddLocationAsync(string name)
    {
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync($"{name} Group"))!.Id;
        return (await customers.AddLocationAsync(customer, name, _town)).Location!.Id;
    }

    private async Task AssignAsync(int location, string repId)
    {
        var place = new PlaceKey(CoverageLevel.Location, location);
        await _coverage.AssignFromPreviewAsync(place, new StaffMember(repId, repId == Colm ? "Colm" : "Aoife", null));
    }
}

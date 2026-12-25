using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class TemporaryClosureStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";
    private const string Office = "office";
    private static readonly DateOnly Today = new(2026, 10, 1);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private TemporaryClosureStore _store = null!;
    private int _customer;
    private int _shop;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        _coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        _store = new TemporaryClosureStore(_db, _coverage, _clock);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        _customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(_customer, "Murphy's Rathdrum", town)).Location!.Id;
        await AssignAsync(Colm);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_LetEitherExtendAndShorten_When_TheOtherRecordedTheClosure()
    {
        ClosedDays first = Days(0, 13);
        ClosedDays extended = Days(0, 20);
        ClosedDays shortened = Days(0, 4);

        Assert.Equal(SetClosureStatus.Saved, (await SetByOfficeAsync(first, null)).Status);
        ClosureDetails seenByRep = (await _store.ReadAsync(_shop, Colm)).Closure!;
        Assert.Equal((first, false, null), (seenByRep.Days, seenByRep.IsByRep, seenByRep.RepName));

        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(SetClosureStatus.Saved, (await SetByRepAsync(extended, first)).Status);
        ClosureDetails seenByOffice = (await _store.FindAsync(_customer, _shop))!.Closure!;
        Assert.Equal((extended, true, null), (seenByOffice.Days, seenByOffice.IsByRep, seenByOffice.RepName));
        Assert.Equal(new DateTimeOffset(2026, 10, 2, 10, 0, 0, TimeSpan.FromHours(1)), seenByOffice.ChangedAt);
        Assert.Null((await _store.ReadAsync(_shop, Colm)).Closure!.RepName);
        Assert.Equal("Colm", (await _store.ReadAsync(_shop, Aoife)).Closure!.RepName);

        Assert.Equal(SetClosureStatus.Saved, (await SetByOfficeAsync(shortened, extended)).Status);
        Assert.Equal(shortened, (await _store.ReadAsync(_shop, Colm)).Closure!.Days);
        Assert.Single(await _db.TemporaryClosures.ToListAsync());
    }

    [Fact]
    public async Task Should_StopBeingClosed_When_TheLastDayIsOverInIreland()
    {
        ClosedDays days = Days(0, 0);
        await SetByRepAsync(days, null);

        // Midnight in Ireland is 23:00 UTC in October's summer time.
        _clock.SetUtcNow(new DateTimeOffset(2026, 10, 1, 22, 59, 0, TimeSpan.Zero));
        Assert.Equal(days, (await _store.ReadAsync(_shop, Colm)).Closure!.Days);
        _clock.SetUtcNow(new DateTimeOffset(2026, 10, 1, 23, 0, 0, TimeSpan.Zero));
        Assert.Equal(new ClosureState(Today.AddDays(1), null), await _store.ReadAsync(_shop, Colm));

        // It has ended, so it can't be extended, but another one can begin.
        Assert.Equal(SetClosureStatus.ClosureChanged, (await SetByRepAsync(Days(0, 5), days)).Status);
        Assert.Equal(SetClosureStatus.Saved, (await SetByRepAsync(Days(1, 5), null)).Status);
        Assert.Equal(2, await _db.TemporaryClosures.CountAsync());
    }

    [Fact]
    public async Task Should_KeepTheDaysItWasClosed_When_ItOpensEarly()
    {
        ClosedDays days = Days(0, 13);
        await SetByOfficeAsync(days, null);
        _clock.Advance(TimeSpan.FromDays(3));

        Assert.Equal(SetClosureStatus.Saved, (await SetByRepAsync(null, days)).Status);
        Assert.Equal(SetClosureStatus.Saved, (await SetByRepAsync(null, days)).Status);

        Assert.Null((await _store.ReadAsync(_shop, Colm)).Closure);
        TemporaryClosure ended = Assert.Single(await _db.TemporaryClosures.AsNoTracking().ToListAsync());
        Assert.Equal((Today, Today.AddDays(2), Colm), (ended.StartsOn, ended.EndsOn, ended.RepId));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public async Task Should_RemoveIt_When_ItIsCancelledBeforeADayHasPassed(int startsIn)
    {
        ClosedDays days = Days(startsIn, 13);
        await SetByRepAsync(days, null);

        Assert.Equal(SetClosureStatus.Saved, (await SetByOfficeAsync(null, days)).Status);

        Assert.Empty(await _db.TemporaryClosures.ToListAsync());
    }

    [Fact]
    public async Task Should_ChangeNothing_When_SomeoneChangedItSince()
    {
        ClosedDays first = Days(0, 13);
        ClosedDays extended = Days(0, 20);
        await SetByRepAsync(first, null);
        await SetByRepAsync(extended, first);

        Assert.Equal(SetClosureStatus.ClosureChanged, (await SetByOfficeAsync(Days(0, 4), first)).Status);
        Assert.Equal(SetClosureStatus.ClosureChanged, (await SetByOfficeAsync(Days(0, 4), null)).Status);
        Assert.Equal(SetClosureStatus.ClosureChanged, (await SetByOfficeAsync(null, first)).Status);

        // Someone who wanted the same has it already.
        Assert.Equal(SetClosureStatus.Saved, (await SetByOfficeAsync(extended, first)).Status);
        ClosureDetails closure = (await _store.ReadAsync(_shop, Colm)).Closure!;
        Assert.Equal((extended, true), (closure.Days, closure.IsByRep));
    }

    [Theory]
    [InlineData(5, 4, "before the first")]
    [InlineData(-5, -1, "today or later")]
    [InlineData(0, 366, "within a year")]
    [InlineData(-366, 5, "more than a year ago")]
    public async Task Should_RefuseTheDays_When_TheyCannotBeRight(int first, int last, string problem)
    {
        SetClosureResult result = await SetByRepAsync(Days(first, last), null);

        Assert.Equal(SetClosureStatus.NotAllowed, result.Status);
        Assert.Contains(problem, result.Problem);
        Assert.Empty(await _db.TemporaryClosures.ToListAsync());
    }

    [Fact]
    public async Task Should_StillExtend_When_ItBeganMoreThanAYearAgo()
    {
        ClosedDays days = Days(-365, 365);
        Assert.Equal(SetClosureStatus.Saved, (await SetByRepAsync(days, null)).Status);
        _clock.Advance(TimeSpan.FromDays(300));

        Assert.Equal(SetClosureStatus.Saved, (await SetByRepAsync(days with { EndsOn = Today.AddDays(600) }, days)).Status);
    }

    [Fact]
    public async Task Should_FindNothing_When_TheLocationIsNotTheCallers()
    {
        ClosedDays days = Days(0, 13);
        await SetByRepAsync(days, null);
        await AssignAsync(Aoife);

        Assert.Equal(SetClosureStatus.NotFound, (await SetByRepAsync(null, days)).Status);
        Assert.Equal(SetClosureStatus.NotFound,
            (await _store.SetByHeadOfficeAsync(_customer + 1, _shop, Office, null, days)).Status);
        Assert.Null(await _store.FindAsync(_customer + 1, _shop));
        Assert.Equal(days, (await _store.ReadAsync(_shop, Aoife)).Closure!.Days);
    }

    private static ClosedDays Days(int first, int last) => new(Today.AddDays(first), Today.AddDays(last));

    private Task<SetClosureResult> SetByRepAsync(ClosedDays? days, ClosedDays? replaces) =>
        _store.SetByRepAsync(_shop, Colm, days, replaces);

    private Task<SetClosureResult> SetByOfficeAsync(ClosedDays? days, ClosedDays? replaces) =>
        _store.SetByHeadOfficeAsync(_customer, _shop, Office, days, replaces);

    private async Task AssignAsync(string repId)
    {
        var place = new PlaceKey(CoverageLevel.Location, _shop);
        AssignmentImpact impact = (await _coverage.PreviewAsync(place, repId))!;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            place,
            new StaffMember(repId, repId == Colm ? "Colm" : "Aoife", null),
            "manager",
            [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }
}

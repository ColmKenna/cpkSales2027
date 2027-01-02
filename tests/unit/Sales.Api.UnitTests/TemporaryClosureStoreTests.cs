using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class TemporaryClosureStoreTests : OrderingTestBase
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";
    private const string Office = "office";
    private static readonly DateOnly Today = new(2026, 10, 1);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero));
    private CoverageStore _coverage = null!;
    private TemporaryClosureStore _store = null!;
    private int _customer;
    private int _shop;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var geography = new GeographyStore(_db);
        _coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        _store = new TemporaryClosureStore(_db, _coverage, _clock);
        int town = await geography.AddTownAsync("Rathdrum");
        var customers = new CustomerStore(_db);
        _customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(_customer, "Murphy's Rathdrum", town)).Location!.Id;
        await AssignAsync(Colm);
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

    [Fact]
    public async Task Should_CountFromWhenTheRepEnteredIt_When_ATabletSendsItDaysLater()
    {
        DateTimeOffset closedAt = _clock.GetUtcNow(), openedAt = closedAt.AddDays(2);
        int[] visits = [await AddVisitAsync(1), await AddVisitAsync(4), await AddVisitAsync(7)];
        _clock.Advance(TimeSpan.FromDays(3));

        Assert.Empty((await SaveCapturedAsync(Days(0, 5), null, closedAt)).Changes);

        TemporaryClosure saved = await _db.TemporaryClosures.AsNoTracking().SingleAsync();
        Assert.Equal(
            (Today, Today.AddDays(5), Colm, closedAt), (saved.StartsOn, saved.EndsOn, saved.RepId, saved.ChangedAtUtc));

        // A day that is over stays as it was planned. Only the visit on a closed day that is still to come needs another.
        Assert.Equal([Today.AddDays(1), null, Today.AddDays(7)], await ScheduledAsync(visits));

        // It was open again on the third day, so the closure ended on the second.
        Assert.Empty((await SaveCapturedAsync(null, Days(0, 5), openedAt)).Changes);
        Assert.Empty((await SaveCapturedAsync(null, Days(0, 5), openedAt)).Changes);
        saved = await _db.TemporaryClosures.AsNoTracking().SingleAsync();
        Assert.Equal((Today, Today.AddDays(1), openedAt), (saved.StartsOn, saved.EndsOn, saved.ChangedAtUtc));
    }

    [Fact]
    public async Task Should_RecordTheDays_When_TheClosureFromATabletIsOverAlready()
    {
        DateTimeOffset at = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromDays(6));

        Assert.Empty((await SaveCapturedAsync(Days(0, 1), null, at)).Changes);
        Assert.Empty((await SaveCapturedAsync(Days(0, 1), null, at)).Changes);

        Assert.Single(await _db.TemporaryClosures.ToListAsync());
        Assert.Null((await _store.ReadAsync(_shop, Colm)).Closure);
    }

    [Fact]
    public async Task Should_KeepWhatSomeoneElseSaved_When_TheTabletDidNotKnowOfIt()
    {
        DateTimeOffset at = _clock.GetUtcNow();
        await SetByOfficeAsync(Days(0, 13), null);
        _clock.Advance(TimeSpan.FromDays(1));

        Assert.All(
            [
                await SaveCapturedAsync(Days(0, 4), null, at),
                await SaveCapturedAsync(Days(0, 4), Days(0, 7), at),
                await SaveCapturedAsync(null, Days(0, 7), at)
            ],
            result => Assert.Equal([CaptureChange.ClosureChanged], result.Changes));
        Assert.Empty((await SaveCapturedAsync(Days(0, 13), null, at)).Changes);

        ClosureDetails closure = (await _store.ReadAsync(_shop, Colm)).Closure!;
        Assert.Equal((Days(0, 13), false), (closure.Days, closure.IsByRep));
    }

    [Fact]
    public async Task Should_SaveItAllTheSame_When_TheLocationWentToAnotherRepSince()
    {
        await AssignAsync(Aoife);

        CapturedClosureResult result = await SaveCapturedAsync(Days(0, 4), null, _clock.GetUtcNow());

        Assert.Equal([CaptureChange.LocationReassigned], result.Changes);
        ClosureDetails closure = (await _store.ReadAsync(_shop, Aoife)).Closure!;
        Assert.Equal((Days(0, 4), "Colm"), (closure.Days, closure.RepName));
    }

    [Fact]
    public async Task Should_SaveNothingFromATablet_When_TheLocationIsClosedForGoodOrTheDaysCannotBeRight()
    {
        Assert.Contains("before the first", (await SaveCapturedAsync(Days(5, 4), null, _clock.GetUtcNow())).Problem);
        Assert.Contains("today or later", (await SaveCapturedAsync(Days(-5, -1), null, _clock.GetUtcNow())).Problem);
        _db.PermanentClosures.Add(new PermanentClosure
        {
            LocationId = _shop, ClosedById = Office, ClosedAtUtc = _clock.GetUtcNow()
        });
        await _db.SaveChangesAsync();

        Assert.Equal(
            [CaptureChange.LocationClosed], (await SaveCapturedAsync(Days(0, 4), null, _clock.GetUtcNow())).Changes);

        Assert.Empty(await _db.TemporaryClosures.ToListAsync());
    }

    private Task<CapturedClosureResult> SaveCapturedAsync(ClosedDays? days, ClosedDays? seen, DateTimeOffset at) =>
        _store.SaveCapturedAsync(_shop, Colm, days, seen, at);

    private async Task<int> AddVisitAsync(int scheduledIn)
    {
        var visit = new VisitDue
        {
            LocationId = _shop, StartsOn = Today.AddDays(-7 - scheduledIn), EndsOn = Today.AddDays(20),
            ScheduledOn = Today.AddDays(scheduledIn), State = VisitDueState.Open
        };
        _db.VisitDues.Add(visit);
        await _db.SaveChangesAsync();
        return visit.Id;
    }

    private async Task<DateOnly?[]> ScheduledAsync(int[] visits) =>
    [
        .. await _db.VisitDues.AsNoTracking().Where(visit => visits.Contains(visit.Id)).OrderBy(visit => visit.Id)
            .Select(visit => visit.ScheduledOn).ToArrayAsync()
    ];

    private static ClosedDays Days(int first, int last) => new(Today.AddDays(first), Today.AddDays(last));

    private Task<SetClosureResult> SetByRepAsync(ClosedDays? days, ClosedDays? replaces) =>
        _store.SetByRepAsync(_shop, Colm, days, replaces);

    private Task<SetClosureResult> SetByOfficeAsync(ClosedDays? days, ClosedDays? replaces) =>
        _store.SetByHeadOfficeAsync(_customer, _shop, Office, days, replaces);

    private async Task AssignAsync(string repId)
    {
        var place = new PlaceKey(CoverageLevel.Location, _shop);
        await _coverage.AssignFromPreviewAsync(place, new StaffMember(repId, repId == Colm ? "Colm" : "Aoife", null));
    }
}

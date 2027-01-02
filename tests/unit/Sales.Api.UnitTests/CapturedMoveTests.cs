using System.Diagnostics;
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
///     Colm owns Murphy's, where a visit is due from Monday 5 to Sunday 11 October. At 9:00 on Thursday 8 October it is
///     scheduled for Friday, and Colm syncs. At 10:00 they move it to Saturday without a connection. Whatever happens at the
///     office happens at 11:00, and the move arrives at 12:00.
/// </summary>
public sealed class CapturedMoveTests(ITestOutputHelper output) : OrderingTestBase
{
    private const string Fiona = "manager-fiona";
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", null);
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 8, 9, 0, 0, TimeSpan.Zero));
    private readonly Guid _snapshot = Guid.NewGuid(), _submission = Guid.NewGuid();
    private CoverageStore _coverage = null!;
    private VisitScheduleStore _schedule = null!;
    private AbsenceVisitStore _decisions = null!;
    private PlannedAbsenceStore _absences = null!;
    private OneOffStore _oneOffs = null!;
    private ManagedAreaStore _areas = null!;
    private int _shop, _visit, _region;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var geography = new GeographyStore(_db);
        var reps = new RepStore(_db);
        var workingDays = new RepWorkingDayStore(_db, reps);
        _coverage = new CoverageStore(_db, geography, reps, _clock);
        _schedule = new VisitScheduleStore(_db, _coverage, _clock);
        _decisions = new AbsenceVisitStore(_db, reps, _clock);
        _absences = new PlannedAbsenceStore(_db, reps, workingDays, _decisions, _clock);
        _oneOffs = new OneOffStore(_db, reps, new LocationSetupStore(_db), new VisitDueStore(_db, _clock), _clock);
        _areas = new ManagedAreaStore(_db);
        _region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", _region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", _region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(customer, "Murphy's", town)).Location!.Id;
        await AssignAsync(Colm, null);
        _visit = await AddVisitAsync(Oct(5), Oct(11));
        Assert.Equal(ScheduleVisitStatus.Saved, (await ScheduleAsync(null, Oct(9))).Status);
        _db.RepSnapshots.Add(new RepSnapshot
        {
            Id = _snapshot, RepId = Colm.Id, TakenAtUtc = _clock.GetUtcNow(), LocationIds = [_shop]
        });
        await _db.SaveChangesAsync();
        _clock.Advance(TimeSpan.FromHours(2));
    }

    [Fact]
    public async Task Should_MoveTheVisitOnce_When_TheMoveArrivesTwice()
    {
        SavedMove saved = await SendAsync();
        Assert.Empty(saved.Changes);
        Assert.Empty(saved.Conflicts);
        VisitDue visit = await ReadAsync();
        Assert.Equal((Oct(10), At(10), null), (visit.ScheduledOn, visit.ScheduledAtUtc, visit.SequenceNumber));

        // What the rep chose on the website since then stays.
        await ScheduleAsync(Oct(10), Oct(11));
        Assert.Equal(saved.Id, (await SendAsync()).Id);
        Assert.Equal(Oct(11), (await ReadAsync()).ScheduledOn);
        Assert.Single(_db.VisitMoves);
    }

    [Fact]
    public async Task Should_TakeTheVisitOffItsDay_When_TheRepOnlyDidThat()
    {
        Assert.Empty((await SendAsync(null)).Conflicts);

        Assert.Null((await ReadAsync()).ScheduledOn);
    }

    [Theory]
    [InlineData("cover", ScheduleConflictReason.Covered)]
    [InlineData("reassign", ScheduleConflictReason.Reassigned)]
    [InlineData("cancel", ScheduleConflictReason.Cancelled)]
    [InlineData("shorten", ScheduleConflictReason.WindowMoved)]
    [InlineData("replan", ScheduleConflictReason.WindowMoved)]
    [InlineData("day off", ScheduleConflictReason.DayOff)]
    [InlineData("closure", ScheduleConflictReason.Closed)]
    internal async Task Should_KeepTheOfficesVersion_When_ItOvertookTheMove(string change, ScheduleConflictReason reason)
    {
        DateOnly? expected = await ChangeAsync(change);

        SavedMove saved = await SendAsync();

        Assert.Equal([reason], saved.Conflicts);
        Assert.Empty(saved.Changes);
        VisitDue? visit = await FindAsync(_visit);
        Assert.Equal(expected, visit?.ScheduledOn);
        ScheduleConflictSummary open = Assert.Single((await ListAsync()).Open);
        Assert.Equal(("Murphy's", "Colm", Oct(9), Oct(10), reason, expected),
            (open.Location, open.RepName, open.From!.Value, open.Day, open.Reason, open.ScheduledOn));
        Assert.Equal(new DateTimeOffset(2026, 10, 8, 11, 0, 0, TimeSpan.FromHours(1)), open.MovedAt);
        Assert.Equal(
            change switch
            {
                "cover" or "reassign" => "Aoife",
                "replan" => null,
                _ => "Colm"
            },
            open.MakerName);
        Assert.Equal(open.Id, Assert.Single(await Conflicts().ListOpenAsync(Colm.Id)).Id);
        Assert.Empty(await Conflicts().ListOpenAsync(Aoife.Id));

        // The second time, the tablet hears the same, and there is no second conflict.
        Assert.Equal([reason], (await SendAsync()).Conflicts);
        Assert.Single((await ListAsync()).Open);
    }

    [Fact]
    public async Task Should_RaiseNoConflict_When_TheRepOnlyTookOffWhatTheOfficeChanged()
    {
        await ChangeAsync("reassign");

        Assert.Empty((await SendAsync(null)).Conflicts);
    }

    [Fact]
    public async Task Should_MoveTheVisit_When_ItsNewWindowStillHasTheDay()
    {
        await _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.EndsOn, Oct(20)));

        Assert.Empty((await SendAsync()).Conflicts);

        Assert.Equal(Oct(10), (await ReadAsync()).ScheduledOn);
    }

    [Fact]
    public async Task Should_MoveTheVisit_When_TheRepAcceptedToBeLate()
    {
        Assert.Empty((await SendAsync(Oct(13))).Conflicts);

        Assert.Equal(Oct(13), (await ReadAsync()).ScheduledOn);
    }

    [Fact]
    public async Task Should_PutTheDayOnTheNewVisit_When_ThePlanWasMadeAgainAroundIt()
    {
        await _db.VisitDues.ExecuteDeleteAsync();
        int replacement = await AddVisitAsync(Oct(7), Oct(20));

        Assert.Empty((await SendAsync()).Conflicts);

        Assert.Equal(Oct(10), (await FindAsync(replacement))!.ScheduledOn);
    }

    [Fact]
    public async Task Should_RaiseNoConflict_When_OnlyTheSuggestedDayDiffers()
    {
        int visit = await AddOneOffAsync(Oct(13));
        await _db.VisitRequests.ExecuteUpdateAsync(request => request.SetProperty(r => r.SuggestedOn, Oct(15)));

        SavedMove saved = await SendAsync(Oct(14), visit, Oct(8), Oct(16), visit);

        Assert.Empty(saved.Conflicts);
        Assert.Equal(Oct(14), (await FindAsync(visit))!.ScheduledOn);
        Assert.Equal(Oct(9), (await ReadAsync()).ScheduledOn);
        Assert.Empty((await ListAsync()).Open);
    }

    [Theory]
    [InlineData(VisitDueState.Done)]
    [InlineData(VisitDueState.Missed)]
    internal async Task Should_OnlySaySo_When_TheVisitIsSettledAlready(VisitDueState state)
    {
        await _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.State, state));

        SavedMove saved = await SendAsync();

        Assert.Equal([CaptureChange.VisitSettled], saved.Changes);
        Assert.Empty(saved.Conflicts);
        Assert.Equal(Oct(9), (await ReadAsync()).ScheduledOn);
    }

    [Theory]
    [InlineData(11)]
    [InlineData(null)]
    public async Task Should_KeepTheRepsLaterChoice_When_TheyMadeItOnTheWebsite(int? later)
    {
        DateOnly? day = later is { } number ? Oct(number) : null;
        Assert.Equal(ScheduleVisitStatus.Saved, (await ScheduleAsync(Oct(9), day)).Status);

        SavedMove saved = await SendAsync();

        Assert.Equal([CaptureChange.VisitMovedLater], saved.Changes);
        Assert.Empty(saved.Conflicts);
        Assert.Equal(day, (await ReadAsync()).ScheduledOn);
    }

    [Fact]
    public async Task Should_RefuseTheMove_When_NoTabletCanHaveMadeIt()
    {
        Assert.Equal(CapturedMoveStatus.NotAllowed, (await TrySendAsync(Oct(7))).Status);
        Assert.Equal(CapturedMoveStatus.NotAllowed, (await TrySendAsync(Oct(9).AddYears(1))).Status);
        Assert.Equal(CapturedMoveStatus.NotInSnapshot, (await TrySendAsync(Oct(10), location: _shop + 1)).Status);
        Assert.Equal(CapturedMoveStatus.NotInSnapshot, (await TrySendAsync(Oct(10), rep: Aoife.Id)).Status);
        await SendAsync();
        Assert.Equal(CapturedMoveStatus.SavedDifferently, (await TrySendAsync(Oct(11))).Status);
    }

    [Fact]
    public async Task Should_ResolveTheConflict_When_TheRepChoosesAnotherDay()
    {
        await ChangeAsync("closure");
        await SendAsync();

        Assert.Equal(ScheduleVisitStatus.Saved, (await ScheduleAsync(Oct(9), Oct(11))).Status);

        await AssertResolvedAsync(ScheduleConflictEnd.DayChosen, Oct(11), "Colm");
    }

    [Fact]
    public async Task Should_ResolveTheConflict_When_TheManagerGivesTheVisitBack()
    {
        await ChangeAsync("reassign");
        await SendAsync();

        await AssignAsync(Colm, Aoife.Id);

        await AssertResolvedAsync(ScheduleConflictEnd.GivenAway, null, "Colm");
    }

    [Theory]
    [InlineData("cancel", ScheduleConflictEnd.Cancelled)]
    [InlineData("made", ScheduleConflictEnd.Made)]
    [InlineData("missed", ScheduleConflictEnd.Missed)]
    [InlineData("shorten", ScheduleConflictEnd.WindowMoved)]
    [InlineData("replan", ScheduleConflictEnd.WindowMoved)]
    [InlineData("take off", ScheduleConflictEnd.DayRemoved)]
    [InlineData("open again", ScheduleConflictEnd.DayFree)]
    internal async Task Should_ResolveTheConflict_When_TheVisitChangesAgain(string change, ScheduleConflictEnd end)
    {
        await ChangeAsync("closure");
        await SendAsync();

        await ChangeAsync(change);

        await AssertResolvedAsync(end, null, null);
    }

    [Fact]
    public async Task Should_ResolveTheConflict_When_TheRepIsNotOffAnyMore()
    {
        await ChangeAsync("day off");
        await SendAsync();

        await _db.PlannedAbsences.ExecuteDeleteAsync();

        await AssertResolvedAsync(ScheduleConflictEnd.DayFree, null, null);
    }

    [Theory]
    [InlineData(true, ScheduleConflictEnd.VisitPlanned)]
    [InlineData(false, ScheduleConflictEnd.DayPassed)]
    internal async Task Should_ResolveTheConflictOfACancelledVisit_When_NothingIsLeftToDecide(
        bool isPlannedAgain, ScheduleConflictEnd end)
    {
        await ChangeAsync("cancel");
        await SendAsync();
        Assert.Single((await ListAsync()).Open);

        _clock.Advance(isPlannedAgain ? TimeSpan.FromMinutes(5) : TimeSpan.FromDays(3));
        if (isPlannedAgain)
            await AddOneOffAsync(null);

        await AssertResolvedAsync(end, null, null);
    }

    [Fact]
    public async Task Should_KeepTheConflictOfACancelledVisitOpen_UntilTheChosenDayIsOver()
    {
        await ChangeAsync("cancel");
        await SendAsync();

        _clock.SetUtcNow(At(12).AddDays(2));
        Assert.Equal(Oct(10), Assert.Single((await ListAsync()).Open).Day);

        _clock.Advance(TimeSpan.FromDays(1));
        await AssertResolvedAsync(ScheduleConflictEnd.DayPassed, null, null);
    }

    [Theory]
    [InlineData(CallChannel.InPerson)]
    [InlineData(CallChannel.Phone)]
    internal async Task Should_ResolveTheConflictOfACancelledVisit_OnlyWhen_SomebodyWentThere(CallChannel channel)
    {
        await ChangeAsync("cancel");
        await SendAsync();

        _clock.Advance(TimeSpan.FromMinutes(5));
        _db.Calls.Add(new Call
        {
            SubmissionId = Guid.NewGuid(), LocationId = _shop, RepId = Colm.Id, Channel = channel, CapturedAtUtc = _clock.GetUtcNow()
        });
        await _db.SaveChangesAsync();

        if (channel == CallChannel.InPerson)
            await AssertResolvedAsync(ScheduleConflictEnd.VisitPlanned, null, null);
        else
            Assert.Single((await ListAsync()).Open);
    }

    [Fact]
    public async Task Should_NameWhoChoseTheDay_When_TheVisitGotANewRepAndANewDay()
    {
        await ChangeAsync("closure");
        await SendAsync();

        await AssignAsync(Aoife, Colm.Id);
        await _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.ScheduledOn, Oct(11)));

        await AssertResolvedAsync(ScheduleConflictEnd.DayChosen, Oct(11), "Aoife");
    }

    [Fact]
    public async Task Should_ResolveTheConflict_When_TheRepIsOffForOnlyAPartOfTheDayNow()
    {
        await ChangeAsync("day off");
        await SendAsync();

        await _db.PlannedAbsences.ExecuteUpdateAsync(absence => absence.SetProperty(a => a.MinutesOff, 120));

        await AssertResolvedAsync(ScheduleConflictEnd.DayFree, null, null);
    }

    [Fact]
    public async Task Should_KeepOneOpenConflict_When_TheRepMovesTheVisitOfflineAgain()
    {
        await ChangeAsync("closure");
        await SendAsync();

        _clock.Advance(TimeSpan.FromMinutes(5));
        CapturedMoveResult second = await TrySendAsync(Oct(10), submission: Guid.NewGuid(), at: _clock.GetUtcNow());

        Assert.Equal([ScheduleConflictReason.Closed], second.Saved!.Conflicts);
        ScheduleConflicts listed = await ListAsync();
        Assert.Single(listed.Open);
        Assert.Equal(ScheduleConflictEnd.MovedAgain, Assert.Single(listed.Resolved).End!.How);
    }

    [Fact]
    public async Task Should_ListTheEarliestDayFirstInTheManagersArea_When_ThereAreSeveral()
    {
        int visit = await AddOneOffAsync(null);
        await _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.State, VisitDueState.Cancelled));
        await SendAsync();
        CapturedMoveResult earlier =
            await TrySendAsync(Oct(9), visit, Oct(8), Oct(16), visit, submission: Guid.NewGuid());
        Assert.Equal(CapturedMoveStatus.Saved, earlier.Status);

        ScheduleConflicts everywhere = await ListAsync();
        Assert.False(everywhere.HasArea);
        Assert.Equal([Oct(9), Oct(10)], everywhere.Open.Select(conflict => conflict.Day));
        Assert.Equal(visit, everywhere.Open[0].OneOff!.Id);

        int elsewhere = (await new GeographyStore(_db).AddAsync("Munster", null, null)).Place!.Id;
        await _areas.SetAsync(Fiona, [new PlaceKey(CoverageLevel.Region, elsewhere)]);
        ScheduleConflicts own = await ListAsync();
        Assert.True(own.HasArea);
        Assert.Empty(own.Open);
        Assert.Equal(2, (await Conflicts().ListAsync(Fiona, true, 1)).Open.Count);
        await _areas.SetAsync(Fiona, [new PlaceKey(CoverageLevel.Region, _region)]);
        Assert.Equal(2, (await ListAsync()).Open.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_SettleMatchingConflictsTogether(bool repOnly)
    {
        await new RepStore(_db).SaveAsync(Aoife);
        var counter = new CommandCounter();
        await using var db = _database.CreateContext(counter);
        var store = new ScheduleConflictStore(db, new ManagedAreaStore(db), _clock);
        for (int i = 0; i < 200; i++)
            AddConflict(i % 5 == 0 ? Colm.Id : Aoife.Id, _shop, i >= 100);
        await _db.SaveChangesAsync();

        // Warm the read and update query plans, then restore the exact same open set.
        await ReadAsync();
        await db.ScheduleConflicts.Where(c => c.End == ScheduleConflictEnd.DayChosen)
            .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.End, (ScheduleConflictEnd?)null)
                .SetProperty(c => c.EndedAtUtc, (DateTimeOffset?)null)
                .SetProperty(c => c.EndedDay, (DateOnly?)null).SetProperty(c => c.EndedMakerId, (string?)null));
        int before = counter.Count;
        var watch = Stopwatch.StartNew();
        await ReadAsync();
        watch.Stop();
        output.WriteLine($"Rep only {repOnly}, 100 open and 100 resolved: {counter.Count - before} commands, {watch.Elapsed.TotalMilliseconds:F2} ms");
        // One scoped read, one maker lookup and one update, plus the rep's resulting list.
        Assert.Equal(repOnly ? 4 : 3, counter.Count - before);
        Assert.Equal(repOnly ? 80 : 0, await db.ScheduleConflicts.CountAsync(c =>
            c.Move.RepId == Aoife.Id && c.EndedAtUtc == null));
        Assert.Equal(20, await db.ScheduleConflicts.CountAsync(c =>
            c.Move.RepId == Colm.Id && c.End == ScheduleConflictEnd.DayChosen && c.EndedDay == Oct(9) &&
            c.EndedMakerId == Colm.Id));
        Assert.Equal(100, await db.ScheduleConflicts.CountAsync(c => c.End == ScheduleConflictEnd.MovedAgain));

        async Task ReadAsync()
        {
            if (repOnly)
                Assert.Empty(await store.ListOpenAsync(Colm.Id));
            else
                await store.SettleAsync();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_LeaveOutsideConflictsForThePollOrAnEverywhereRead(bool poll)
    {
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Munster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Cork", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Cobh", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Other Group"))!.Id;
        int outside = (await customers.AddLocationAsync(customer, "Outside", town)).Location!.Id;
        await _areas.SetAsync(Fiona, [new PlaceKey(CoverageLevel.Region, _region)]);
        AddConflict(Colm.Id, _shop);
        AddConflict(Colm.Id, outside);
        await _db.SaveChangesAsync();

        ScheduleConflicts own = await ListAsync();
        Assert.Equal(_shop, Assert.Single(own.Resolved).LocationId);
        Assert.Equal(outside, await _db.ScheduleConflicts.Where(c => c.EndedAtUtc == null)
            .Select(c => c.Move.LocationId).SingleAsync());
        if (poll)
        {
            var counter = new CommandCounter();
            await using var db = _database.CreateContext(counter);
            await new ScheduleConflictStore(db, new ManagedAreaStore(db), _clock).SettleAsync();
            Assert.Equal(2, counter.Count); // Deleted visit needs no maker lookup.
        }
        else
            Assert.Equal(2, (await Conflicts().ListAsync(Fiona, true, 1)).Resolved.Count);

        Assert.Equal(ScheduleConflictEnd.WindowMoved, await _db.ScheduleConflicts
            .Where(c => c.Move.LocationId == outside).Select(c => c.End).SingleAsync());
    }

    private void AddConflict(string repId, int shop, bool resolved = false)
    {
        _db.ScheduleConflicts.Add(new ScheduleConflict
        {
            Move = new VisitMove
            {
                RepId = repId, SubmissionId = Guid.NewGuid(), SnapshotId = _snapshot, LocationId = shop,
                OneOffId = null, From = Oct(8), Day = Oct(10), CapturedAtUtc = At(10)
            },
            VisitDueId = shop == _shop ? _visit : null, Reason = ScheduleConflictReason.WindowMoved,
            RaisedAtUtc = At(11), State = VisitDueState.Open, StartsOn = Oct(5), EndsOn = Oct(11),
            ScheduledOn = Oct(8), MakerId = Colm.Id,
            End = resolved ? ScheduleConflictEnd.MovedAgain : null, EndedAtUtc = resolved ? At(11) : null
        });
    }

    private static DateOnly Oct(int day) => new(2026, 10, day);

    private static DateTimeOffset At(int hour) => new(2026, 10, 8, hour, 0, 0, TimeSpan.Zero);

    // Each has a context of its own, as every request does.
    private ScheduleConflictStore Conflicts()
    {
        OrderingDbContext db = _database.CreateContext();
        return new ScheduleConflictStore(db, new ManagedAreaStore(db), _clock);
    }

    private Task<ScheduleConflicts> ListAsync() => Conflicts().ListAsync(Fiona, false, 1);

    private async Task AssertResolvedAsync(ScheduleConflictEnd how, DateOnly? day, string? rep)
    {
        ScheduleConflicts listed = await ListAsync();
        Assert.Empty(listed.Open);
        ScheduleConflictEnding end = Assert.Single(listed.Resolved).End!;
        Assert.Equal((how, day, rep), (end.How, end.Day, end.RepName));
        Assert.Equal(_clock.GetUtcNow(), end.At);
    }

    private Task<SavedMove> SendAsync() => SendAsync(Oct(10));

    private async Task<SavedMove> SendAsync(
        DateOnly? day, int? visit = null, DateOnly? startsOn = null, DateOnly? endsOn = null, int? oneOff = null)
    {
        if (_clock.GetUtcNow() < At(12))
            _clock.SetUtcNow(At(12));
        CapturedMoveResult result = await TrySendAsync(day, visit, startsOn, endsOn, oneOff);
        Assert.Equal(CapturedMoveStatus.Saved, result.Status);
        return result.Saved!;
    }

    private async Task<CapturedMoveResult> TrySendAsync(
        DateOnly? day,
        int? visit = null,
        DateOnly? startsOn = null,
        DateOnly? endsOn = null,
        int? oneOff = null,
        Guid? submission = null,
        DateTimeOffset? at = null,
        int? location = null,
        string? rep = null)
    {
        await using OrderingDbContext db = _database.CreateContext();
        return await new CapturedMoveStore(
                db, new ScheduleConflictStore(db, new ManagedAreaStore(db), _clock), _clock)
            .SaveAsync(location ?? _shop, rep ?? Colm.Id, new CapturedMove(
                submission ?? _submission,
                new OfflineCapture(_snapshot, at ?? At(10)),
                oneOff,
                Oct(9),
                day,
                [new SeenVisit(visit ?? _visit, startsOn ?? Oct(5), endsOn ?? Oct(11))]));
    }

    private Task<VisitDue?> FindAsync(int id) => _db.VisitDues.AsNoTracking().SingleOrDefaultAsync(due => due.Id == id);

    private async Task<VisitDue> ReadAsync() => (await FindAsync(_visit))!;

    private Task<ScheduleVisitResult> ScheduleAsync(DateOnly? from, DateOnly? day)
    {
        _db.ChangeTracker.Clear();
        return _schedule.SetDayAsync(_shop, Colm.Id, from, day, false);
    }

    /// <summary>Changes the visit without the tablet. Returns the day that it then has.</summary>
    private async Task<DateOnly?> ChangeAsync(string change)
    {
        _db.ChangeTracker.Clear();
        switch (change)
        {
            case "cover":
                var off = new AbsentDays(Oct(9), Oct(11), null);
                await _absences.RecordAsync(Colm, off, null, Fiona);
                DecideVisitsResult decided = await _decisions.DecideAsync(
                    (await _db.PlannedAbsences.SingleAsync()).Id, off, [_visit],
                    new VisitDecision(AbsenceDecision.Cover, CoveringRep: Aoife), false, Fiona);
                Assert.Equal(1, decided.Count);
                return null;
            case "reassign":
                await AssignAsync(Aoife, Colm.Id);
                return (await ReadAsync()).ScheduledOn;
            case "cancel" or "made" or "missed":
                VisitDueState state = change switch
                {
                    "cancel" => VisitDueState.Cancelled,
                    "made" => VisitDueState.Done,
                    _ => VisitDueState.Missed
                };
                await _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.State, state));
                return Oct(9);
            case "shorten":
                await _db.VisitDues.ExecuteUpdateAsync(due => due.SetProperty(d => d.EndsOn, Oct(9)));
                return Oct(9);
            case "replan":
                await _db.VisitDues.ExecuteDeleteAsync();
                await AddVisitAsync(Oct(12), Oct(18));
                return null;
            case "take off":
                await ScheduleAsync(Oct(9), null);
                return null;
            case "day off":
                await _absences.RecordAsync(Colm, new AbsentDays(Oct(10), Oct(10), null), null, Fiona);
                return Oct(9);
            case "closure":
                _db.TemporaryClosures.Add(new TemporaryClosure
                {
                    LocationId = _shop, StartsOn = Oct(10), EndsOn = Oct(10), ChangedById = "office",
                    ChangedAtUtc = _clock.GetUtcNow()
                });
                await _db.SaveChangesAsync();
                return Oct(9);
            default:
                await _db.TemporaryClosures.ExecuteDeleteAsync();
                return Oct(9);
        }
    }

    private async Task<int> AddVisitAsync(DateOnly startsOn, DateOnly endsOn)
    {
        var visit = new VisitDue
        {
            LocationId = _shop, StartsOn = startsOn, EndsOn = endsOn, State = VisitDueState.Open
        };
        _db.VisitDues.Add(visit);
        await _db.SaveChangesAsync();
        return visit.Id;
    }

    private async Task<int> AddOneOffAsync(DateOnly? suggested) => (await _oneOffs.CreateAsync(
        _shop,
        new OneOffEntry(Guid.NewGuid(), Colm, Colm.Id, Oct(8), Oct(16), "Range order closes", 1, suggested, 45),
        Fiona)).Id!.Value;

    private async Task AssignAsync(StaffMember rep, string? from) =>
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, _shop), rep, Fiona, [new ExpectedMove(from, 1)]));
}

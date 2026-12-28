using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class VisitDueStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private const string Fiona = "manager-fiona";
    private static readonly DateOnly CycleStart = new(2026, 10, 5);

    // Thursday, four days before the cycle starts.
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private VisitDueStore _store = null!;
    private VisitPlanStore _plans = null!;
    private PermanentClosureStore _closures = null!;
    private TemporaryClosureStore _temporary = null!;
    private CallStore _calls = null!;
    private int _customer;
    private int _shop;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        _customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(_customer, "Murphy's Rathdrum", town)).Location!.Id;
        var coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, _shop), new StaffMember(Colm, "Colm", null), Fiona,
            [new ExpectedMove(null, 1)]));
        _store = new VisitDueStore(_db, _clock);
        _plans = new VisitPlanStore(_db, new LocationSetupStore(_db), _store, _clock);
        _closures = new PermanentClosureStore(_db, _clock);
        _temporary = new TemporaryClosureStore(_db, coverage, _clock);
        _calls = new CallStore(_db, coverage, new RepProductStore(_db, _clock), _clock);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_RecheckSeveralSitesAndRemoveOrphans_When_PollingAfterPlansChange()
    {
        await SetPlanAsync(4, CycleStart);
        int town = await _db.Locations.Where(l => l.Id == _shop).Select(l => l.TownId).SingleAsync();
        var customers = new CustomerStore(_db);
        int other = (await customers.AddLocationAsync(_customer, "Other shop", town)).Location!.Id;
        await customers.AddLocationAsync(_customer, "No plan", town);
        await _plans.SetAsync(other, new VisitPlan(4, null, CycleStart), (await _plans.FindAsync(other))!.Visits.Own, Fiona);

        await _db.LocationVisitPlans.Where(plan => plan.LocationId == _shop).ExecuteDeleteAsync();
        await _db.VisitDues.Where(due => due.LocationId == other).ExecuteDeleteAsync();

        Assert.Equal(2, await _store.GenerateAsync());
        Assert.Empty(await _store.ListAsync(_shop));
        Assert.Equal(3, (await _store.ListAsync(other)).Count);
        Assert.Equal(0, await _store.GenerateAsync());
    }

    [Fact]
    public async Task Should_KeepToTheCalendar_When_AVisitIsEarlyOrLate()
    {
        await SetPlanAsync(4, CycleStart);

        // Every period that begins within 12 weeks of today, which is 24 December.
        Assert.Equal(["5 Oct-1 Nov Open", "2 Nov-29 Nov Open", "30 Nov-27 Dec Open"], await ListAsync());
        Assert.Equal(0, await _store.GenerateAsync());

        // Early in the first period, and only on the last day of the second.
        GoTo(2026, 10, 5);
        int early = await VisitAsync();
        GoTo(2026, 11, 29);
        int late = await VisitAsync();
        Assert.Equal(1, await _store.GenerateAsync());
        Assert.Equal(
            ["2 Nov-29 Nov Done", "30 Nov-27 Dec Open", "28 Dec-24 Jan Open", "25 Jan-21 Feb Open"], await ListAsync());
        Assert.Equal(
            [early, late, null, null, null],
            await _db.VisitDues.OrderBy(due => due.StartsOn).Select(due => due.CallId).ToListAsync());
    }

    [Fact]
    public async Task Should_ShareOneCalendar_When_TheFrequencyComesFromProfiles()
    {
        await AddProfileAsync("Large pharmacy", 4);
        await AddProfileAsync("Busy", 2);
        await AddProfileAsync("No visits", null);

        Assert.Equal(1, await _store.GenerateAsync());

        // Every other Monday since 5 January 2026, for the most demanding profile.
        List<string> dues = await ListAsync();
        Assert.Equal(["28 Sep-11 Oct Open", "12 Oct-25 Oct Open"], dues.Take(2));
        Assert.Equal("21 Dec-3 Jan Open", dues[^1]);
        Assert.Equal(0, (new DateOnly(2026, 9, 28).DayNumber - VisitPlanRules.UsualCycleStart.DayNumber) % 14);
        Assert.Equal(DayOfWeek.Monday, VisitPlanRules.UsualCycleStart.DayOfWeek);
    }

    [Fact]
    public async Task Should_GenerateNothing_When_NoFrequencyIsSet()
    {
        await SetPlanAsync(null, CycleStart);

        Assert.Equal(0, await _store.GenerateAsync());
        Assert.Empty(await ListAsync());
    }

    [Fact]
    public async Task Should_StayOverdue_When_ThePeriodEndsWithoutAVisit()
    {
        await SetPlanAsync(4, CycleStart);

        GoTo(2026, 11, 1);
        Assert.False((await _store.ListAsync(_shop))[0].IsOverdue);
        GoTo(2026, 11, 2);
        await _store.GenerateAsync();
        Assert.Equal(
            ["5 Oct-1 Nov Overdue", "2 Nov-29 Nov Open", "30 Nov-27 Dec Open", "28 Dec-24 Jan Open", "25 Jan-21 Feb Open"],
            await ListAsync());

        // Not even a plan without visits takes it away. One visit completes it together with the current one.
        await SetPlanAsync(null, null);
        Assert.Equal(["5 Oct-1 Nov Overdue"], await ListAsync());
        await SetPlanAsync(4, CycleStart);
        await SaveCallAsync(CallChannel.Phone);
        Assert.Equal(["5 Oct-1 Nov Overdue", "2 Nov-29 Nov Open"], (await ListAsync()).Take(2));
        await VisitAsync();
        Assert.Equal(["2 Nov-29 Nov Done", "30 Nov-27 Dec Open"], (await ListAsync()).Take(2));
        Assert.Equal(2, await _db.VisitDues.CountAsync(due => due.State == VisitDueState.Done));
    }

    [Fact]
    public async Task Should_FollowTheNewPlan_When_ItChangesDuringAPeriod()
    {
        await SetPlanAsync(4, CycleStart);
        GoTo(2026, 10, 8);
        await VisitAsync();

        // The visit counts for the new period that it was in, and not for the next one.
        GoTo(2026, 10, 14);
        await SetPlanAsync(1, new DateOnly(2026, 10, 7));
        Assert.Equal(["5 Oct-1 Nov Done", "14 Oct-20 Oct Open", "21 Oct-27 Oct Open"], (await ListAsync()).Take(3));
        await SetPlanAsync(2, new DateOnly(2026, 10, 7));
        Assert.Equal(["5 Oct-1 Nov Done", "7 Oct-20 Oct Done", "21 Oct-3 Nov Open"], (await ListAsync()).Take(3));

        // A visit due with the same first day gets the new last day.
        GoTo(2026, 10, 22);
        int id = await _db.VisitDues.Where(d => d.StartsOn == new DateOnly(2026, 10, 21)).Select(d => d.Id).SingleAsync();
        await SetPlanAsync(1, new DateOnly(2026, 10, 7));
        Assert.Contains("21 Oct-27 Oct Open", await ListAsync());
        Assert.True(await _db.VisitDues.AnyAsync(due => due.Id == id));
    }

    [Fact]
    public async Task Should_KeepTheScheduledDayAndItsDuration_When_ThePlanChanges()
    {
        await SetPlanAsync(4, CycleStart);
        GoTo(2026, 10, 14);
        await _db.VisitDues.Where(due => due.StartsOn == CycleStart).ExecuteUpdateAsync(
            due => due.SetProperty(d => d.ScheduledOn, new DateOnly(2026, 10, 21)).SetProperty(d => d.Minutes, 60)
                .SetProperty(d => d.ScheduledAtUtc, new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero))
                .SetProperty(d => d.SequenceNumber, 3),
            TestContext.Current.CancellationToken);

        // The periods begin a week later now, and then get shorter.
        await SetPlanAsync(4, CycleStart.AddDays(7));
        Assert.Equal(["12 Oct 60 set 1 Oct, 3"], await ScheduledAsync());
        await SetPlanAsync(1, CycleStart.AddDays(7));
        Assert.Equal(["19 Oct 60 set 1 Oct, 3"], await ScheduledAsync());
        Assert.Single(await _db.VisitDues.Where(due => due.Minutes != null).ToListAsync(TestContext.Current.CancellationToken));
        await SetPlanAsync(null, null);
        Assert.Empty(await ScheduledAsync());

        async Task<string[]> ScheduledAsync() =>
        [
            .. (await _db.VisitDues.AsNoTracking().Where(due => due.ScheduledOn == new DateOnly(2026, 10, 21)).ToListAsync())
            .Select(due => FormattableString.Invariant($"{due.StartsOn:d MMM} {due.Minutes} set {due.ScheduledAtUtc:d MMM}, {due.SequenceNumber}"))
        ];
    }

    [Fact]
    public async Task Should_KeepAnExtendedDeadline_When_VisitsAreGeneratedAgain()
    {
        await SetPlanAsync(4, CycleStart);
        VisitDue extended = await _db.VisitDues.SingleAsync(
            due => due.StartsOn == CycleStart, TestContext.Current.CancellationToken);
        extended.SetDeadline(extended.PeriodEndsOn, new DateOnly(2026, 11, 9));
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, await _store.GenerateAsync());

        // A new last day of the period doesn't take the extension away.
        await SetPlanAsync(2, CycleStart);
        Assert.Equal(["5 Oct-9 Nov Open", "19 Oct-1 Nov Open"], (await ListAsync()).Take(2));

        // It is still on time after its period, and one visit completes it with the current one.
        GoTo(2026, 11, 5);
        await _store.GenerateAsync();
        Assert.Equal(["5 Oct-9 Nov Open", "19 Oct-1 Nov Overdue", "2 Nov-15 Nov Open"], (await ListAsync()).Take(3));
        await VisitAsync();
        Assert.Equal(["5 Oct-9 Nov Done", "2 Nov-15 Nov Done"], (await ListAsync()).Take(2));
    }

    [Fact]
    public async Task Should_CancelAndResumeFromTheNextPeriod_When_TheLocationIsClosedAndReopened()
    {
        await SetPlanAsync(4, CycleStart);
        GoTo(2026, 11, 3);
        await _store.GenerateAsync();
        Assert.Equal(2, (await _closures.FindAsync(_customer, _shop))!.OpenVisits);

        Assert.Equal(0, (await _closures.SetAsync(_customer, _shop, true, "office"))!.OpenVisits);
        Assert.Equal(["2 Nov-29 Nov Cancelled"], await ListAsync());
        Assert.Equal(2, await _db.VisitDues.CountAsync(due => due.State == VisitDueState.Cancelled));
        Assert.Equal(0, await _store.GenerateAsync());

        GoTo(2026, 11, 10);
        await _closures.SetAsync(_customer, _shop, false, "office");
        Assert.Equal(1, await _store.GenerateAsync());
        string[] resumed = ["2 Nov-29 Nov Cancelled", "30 Nov-27 Dec Open", "28 Dec-24 Jan Open", "25 Jan-21 Feb Open"];
        Assert.Equal(resumed, await ListAsync());

        // Another plan does not bring back the period that it was reopened in either.
        await SetPlanAsync(4, new DateOnly(2026, 11, 9));
        Assert.Equal(["2 Nov-29 Nov Cancelled", "7 Dec-3 Jan Open"], (await ListAsync()).Take(2));
    }

    [Fact]
    public async Task Should_SkipOnlyWholePeriods_When_TheLocationIsTemporarilyClosed()
    {
        await SetPlanAsync(2, CycleStart);
        var days = new ClosedDays(new DateOnly(2026, 10, 10), new DateOnly(2026, 11, 1));
        Assert.Equal(SetClosureStatus.Saved, (await _temporary.SetByRepAsync(_shop, Colm, days, null)).Status);

        Assert.Equal(1, await _store.GenerateAsync());
        Assert.Equal(["5 Oct-18 Oct Open", "2 Nov-15 Nov Open"], (await ListAsync()).Take(2));

        // It opens again before the period is over, so there is time for a visit after all.
        GoTo(2026, 10, 28);
        Assert.Equal(SetClosureStatus.Saved, (await _temporary.SetByRepAsync(_shop, Colm, null, days)).Status);
        await _store.GenerateAsync();
        Assert.Equal(
            ["5 Oct-18 Oct Overdue", "19 Oct-1 Nov Open", "2 Nov-15 Nov Open"], (await ListAsync()).Take(3));
    }

    [Fact]
    public async Task Should_CompleteTheVisit_When_APhoneCallIsCorrectedToOneInPerson()
    {
        await SetPlanAsync(4, CycleStart);
        GoTo(2026, 10, 6);
        int call = await SaveCallAsync(CallChannel.Phone);
        GoTo(2026, 11, 3);
        var corrections = new CallCorrectionStore(_db, new RepProductStore(_db, _clock));

        await CorrectAsync(0, CallChannel.InPerson);
        Assert.Equal(["2 Nov-29 Nov Open", "30 Nov-27 Dec Open"], (await ListAsync()).Take(2));
        await CorrectAsync(1, CallChannel.Phone);

        VisitDue due = await _db.VisitDues.AsNoTracking().OrderBy(d => d.StartsOn).FirstAsync();
        Assert.Equal((VisitDueState.Done, call), (due.State, due.CallId!.Value));

        async Task CorrectAsync(int revision, CallChannel channel) => Assert.Equal(
            CorrectCallStatus.Corrected,
            await corrections.CorrectAsync(_shop, Colm, call, new CallCorrection(revision, channel, "New range", [])));
    }

    [Fact]
    public async Task Should_TryAgainAMinuteLater_When_TheServiceCannotReachTheDatabase()
    {
        await AddProfileAsync("Large pharmacy", 4);
        var logger = new RecordingLogger<VisitDueService>();
        int attempts = 0;
        await using ServiceProvider services = new ServiceCollection()
            .AddScoped(_ => Interlocked.Increment(ref attempts) == 1
                ? throw new InvalidOperationException("The database is away.")
                : new VisitDueStore(_database.CreateContext(), _clock))
            .AddScoped(_ =>
            {
                OrderingDbContext db = _database.CreateContext();
                return new ScheduleConflictStore(db, new ManagedAreaStore(db), _clock);
            })
            .BuildServiceProvider();
        using var service = new VisitDueService(services.GetRequiredService<IServiceScopeFactory>(), _clock, logger);

        await service.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => logger.Entries.Count == 1);
        Assert.Equal(LogLevel.Error, logger.Entries[0].Level);
        await WaitUntilAsync(() =>
        {
            _clock.Advance(TimeSpan.FromSeconds(20));
            return logger.Entries.Count == 2;
        });
        await service.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Updated the visits due at 1 locations.", logger.Entries[1].Message);
        Assert.NotEmpty(await ListAsync());
    }

    private static async Task WaitUntilAsync(Func<bool> isDone)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (!isDone())
            await Task.Delay(20, timeout.Token);
    }

    private void GoTo(int year, int month, int day) =>
        _clock.SetUtcNow(new DateTimeOffset(year, month, day, 9, 0, 0, TimeSpan.Zero));

    /// <summary>Lists the visits due, such as "5 Oct-1 Nov Open".</summary>
    private async Task<List<string>> ListAsync() =>
    [
        .. (await _store.ListAsync(_shop)).Select(due => FormattableString.Invariant(
            $"{due.StartsOn:d MMM}-{due.EndsOn:d MMM} {(due.IsOverdue ? "Overdue" : due.State)}"))
    ];

    private async Task SetPlanAsync(int? everyWeeks, DateOnly? cycleStart) =>
        Assert.Equal(SetVisitPlanStatus.Saved, (await _plans.SetAsync(
            _shop, new VisitPlan(everyWeeks, null, cycleStart), (await _plans.FindAsync(_shop))!.Visits.Own, Fiona)).Status);

    private async Task AddProfileAsync(string name, int? everyWeeks)
    {
        var profiles = new LocationProfileStore(_db);
        int profile = (await profiles.AddAsync(name))!.Id;
        await profiles.SetVisitsAsync(profile, everyWeeks, 30, new LocationProfileImpact(0, 0));
        _db.LocationProfileLinks.Add(new LocationProfileLink { LocationId = _shop, ProfileId = profile });
        await _db.SaveChangesAsync();
    }

    private Task<int> VisitAsync() => SaveCallAsync(CallChannel.InPerson);

    private async Task<int> SaveCallAsync(CallChannel channel)
    {
        SaveCallResult result = await _calls.SaveAsync(
            _shop, Colm, new CallSubmission(Guid.NewGuid(), channel, "New range", [], []));
        Assert.Equal(SaveCallStatus.Saved, result.Status);
        return result.CallId!.Value;
    }
}

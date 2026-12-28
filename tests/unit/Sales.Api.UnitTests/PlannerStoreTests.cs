using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class PlannerStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";

    // Wednesday, in the week from 12 to 18 October.
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private PlannerStore _store = null!;
    private int _county;
    private int _town;
    private int _customer;
    private int _shop;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        _county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        _town = (await geography.AddAsync("Rathdrum", region, _county)).Place!.Id;
        _customer = (await new CustomerStore(_db).AddAsync("Murphy Group"))!.Id;
        _coverage = new CoverageStore(_db, geography, new RepStore(_db), _clock);
        _shop = await AddShopAsync("Murphy's");
        await AssignAsync(_shop, Colm);
        _store = new PlannerStore(
            _db, new LocationSetupStore(_db), new RepWorkingDayStore(_db, new RepStore(_db)),
            new BusinessCalendar(_clock));
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ShowWhatIsScheduledInTheWeekAndWhatCanStillBe_When_AWeekIsRead()
    {
        await AddVisitAsync(Oct(1), Oct(7));
        await AddVisitAsync(Oct(8), Oct(14), scheduledOn: Oct(13), minutes: 25);
        await AddVisitAsync(Oct(15), Oct(18), scheduledOn: Oct(18), state: VisitDueState.Done);
        await AddVisitAsync(Oct(19), Oct(25));
        await AddVisitAsync(Oct(26), Oct(31), scheduledOn: Oct(19));

        RepPlanner planner = await _store.ReadAsync(Colm, null);
        Assert.Equal((Oct(14), Oct(12)), (planner.Today, planner.WeekStartsOn));
        PlannedLocation location = Assert.Single(planner.Locations);
        int[] ids = [.. _db.VisitDues.OrderBy(due => due.StartsOn).Select(due => due.Id)];
        Assert.Equal(("Murphy's", "Rathdrum", "Murphy Group"),
            (location.Location.Name, location.Location.Town.Name, location.Customer));
        Assert.Equal(
            [
                new PlannedVisit(ids[0], Oct(1), Oct(7), VisitDueState.Open, true, null, true, null, null, null, false, null, null),
                new PlannedVisit(ids[1], Oct(8), Oct(14), VisitDueState.Open, false, Oct(13), true, null, null, 25, false, null, null),
                new PlannedVisit(ids[2], Oct(15), Oct(18), VisitDueState.Done, false, Oct(18), false, null, null, null, false, null, null)
            ],
            location.Visits);

        // The next week has the visits that begin in it, and still those that need a day.
        RepPlanner next = await _store.ReadAsync(Colm, Oct(25));
        Assert.Equal(Oct(19), next.WeekStartsOn);
        Assert.Equal([Oct(1), Oct(8), Oct(19), Oct(26)], Assert.Single(next.Locations).Visits.Select(visit => visit.StartsOn));

        // A tablet gets both at once.
        RepPlanner both = await _store.ReadAsync(Colm, null, 2);
        Assert.Equal((Oct(12), 5), (both.WeekStartsOn, Assert.Single(both.Locations).Visits.Count));
    }

    [Fact]
    public async Task Should_LeaveOutVisits_When_TheyAreCancelledDoneWithoutADayOrNotTheReps()
    {
        await AddVisitAsync(Oct(1), Oct(11), state: VisitDueState.Done);
        await AddVisitAsync(Oct(12), Oct(18), scheduledOn: Oct(14), state: VisitDueState.Cancelled);
        await AddVisitAsync(Oct(12), Oct(18), shop: await AddShopAsync("Nobody's"));
        int other = await AddShopAsync("Aoife's");
        await AssignAsync(other, "rep-aoife");
        await AddVisitAsync(Oct(12), Oct(18), shop: other);

        // Colm helps there as a specialist, but the visits are Aoife's.
        var specialists = new SpecialistStore(_db, new RepStore(_db), new RepProductStore(_db, _clock), _clock);
        _db.SpecialistAssignments.Add(new SpecialistAssignment
        {
            RepId = Colm, AssignedById = "manager", AssignedAtUtc = _clock.GetUtcNow(),
            Groups = [new SpecialistScopeGroup { CountyId = _county }]
        });
        await _db.SaveChangesAsync();
        Assert.NotEmpty(await specialists.ListAtAsync(other));

        Assert.Empty((await _store.ReadAsync(Colm, null)).Locations);
        Assert.Equal("Aoife's", Assert.Single((await _store.ReadAsync("rep-aoife", null)).Locations).Location.Name);
    }

    [Fact]
    public async Task Should_GiveTheStandingPositionAndTheClosure_When_TheLocationHasThem()
    {
        await AddVisitAsync(Oct(12), Oct(18));
        PlannedLocation before = Assert.Single((await _store.ReadAsync(Colm, null)).Locations);
        Assert.Equal((null, null, null), (before.Position, before.TownPosition, before.Closure));

        (await _db.Towns.FindAsync([_town], TestContext.Current.CancellationToken))!.Position = new GeoPosition(52.93, -6.23);
        _db.LocationPositions.AddRange(PositionAt(52.1), PositionAt(52.2), PositionAt(52.3, isReverted: true));
        _db.TemporaryClosures.AddRange(ClosedOn(Oct(1), Oct(13)), ClosedOn(Oct(14), Oct(16)));
        await _db.SaveChangesAsync();

        PlannedLocation after = Assert.Single((await _store.ReadAsync(Colm, null)).Locations);
        Assert.Equal(new GeoPosition(52.2, -6.2), after.Position);
        Assert.Equal(new GeoPosition(52.93, -6.23), after.TownPosition);
        Assert.Equal(new ClosedDays(Oct(14), Oct(16)), after.Closure);

        LocationPosition PositionAt(double latitude, bool isReverted = false) => new()
        {
            LocationId = _shop, Latitude = latitude, Longitude = -6.2, AccuracyMetres = 10, RepId = Colm,
            CapturedAtUtc = _clock.GetUtcNow(), RevertedAtUtc = isReverted ? _clock.GetUtcNow() : null
        };

        TemporaryClosure ClosedOn(DateOnly first, DateOnly last) => new()
        {
            LocationId = _shop, StartsOn = first, EndsOn = last, ChangedById = Colm, ChangedAtUtc = _clock.GetUtcNow()
        };
    }

    [Fact]
    public async Task Should_GiveEachLocationsDurationAndTheRepsWorkingDay_When_TheyAreSetOrNot()
    {
        int own = await AddShopAsync("Own"), bare = await AddShopAsync("Bare");
        foreach (int shop in new[] { own, bare })
            await AssignAsync(shop, Colm);
        foreach (int shop in new[] { _shop, own, bare })
            await AddVisitAsync(Oct(12), Oct(18), shop: shop);
        LocationProfile[] profiles =
            [ProfileOf("Chain", 30), ProfileOf("Large pharmacy", 45), ProfileOf("Rural", null)];
        _db.LocationProfiles.AddRange(profiles);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        _db.LocationProfileLinks.AddRange(new[] { _shop, own }.SelectMany(shop => profiles.Select(
            profile => new LocationProfileLink { LocationId = shop, ProfileId = profile.Id })));
        _db.LocationProfileLinks.Add(new LocationProfileLink { LocationId = bare, ProfileId = profiles[2].Id });
        _db.LocationVisitPlans.AddRange(PlanFor(own, 20), PlanFor(_shop, null));
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        RepPlanner planner = await _store.ReadAsync(Colm, null);
        Assert.Equal(new WorkingDay(480, 15), planner.WorkingDay);
        Assert.Equal(
            [("Bare", null), ("Murphy's", 45), ("Own", 20)],
            planner.Locations.Select(l => (l.Location.Name, l.Minutes)).OrderBy(l => l.Name));
        var setups = new LocationSetupStore(_db);
        foreach (PlannedLocation location in planner.Locations)
            Assert.Equal((await setups.ReadVisitsAsync(location.Location.Id)).Minutes, location.Minutes);

        var workingDays = new RepWorkingDayStore(_db, new RepStore(_db));
        await workingDays.SetAsync(new StaffMember(Colm, "Colm", null), new WorkingDay(450, 0));
        await workingDays.SetAsync(new StaffMember("rep-new", "New", null), new WorkingDay(240, 30));
        Assert.Equal(new WorkingDay(450, 0), (await _store.ReadAsync(Colm, null)).WorkingDay);
        IReadOnlyDictionary<string, WorkingDay> all = await workingDays.ListAsync();
        Assert.Equal((2, new WorkingDay(240, 30)), (all.Count, all["rep-new"]));

        static LocationProfile ProfileOf(string name, int? minutes) =>
            new() { Name = name, NormalizedName = name.ToUpperInvariant(), VisitMinutes = minutes };

        LocationVisitPlan PlanFor(int shop, int? minutes) => new()
        {
            LocationId = shop, Minutes = minutes, CycleStart = Oct(12), ChangedById = "manager",
            ChangedAtUtc = _clock.GetUtcNow()
        };
    }

    [Theory]
    [InlineData("0001-01-01", "2025-10-13")]
    [InlineData("2026-10-12", "2026-10-12")]
    [InlineData("2026-10-18", "2026-10-12")]
    [InlineData("9999-12-31", "2027-10-11")]
    public async Task Should_StartOnTheMondayWithinAYear_When_AnyDayIsAskedFor(string day, string monday) =>
        Assert.Equal(DateOnly.Parse(monday), (await _store.ReadAsync(Colm, DateOnly.Parse(day))).WeekStartsOn);

    private static DateOnly Oct(int day) => new(2026, 10, day);

    private async Task<int> AddShopAsync(string name) =>
        (await new CustomerStore(_db).AddLocationAsync(_customer, name, _town)).Location!.Id;

    private async Task AssignAsync(int shop, string rep) =>
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, shop), new StaffMember(rep, rep, null), "manager",
            [new ExpectedMove(null, 1)]));

    private async Task AddVisitAsync(
        DateOnly startsOn,
        DateOnly endsOn,
        DateOnly? scheduledOn = null,
        VisitDueState state = VisitDueState.Open,
        int? shop = null,
        int? minutes = null)
    {
        _db.VisitDues.Add(new VisitDue
        {
            LocationId = shop ?? _shop, StartsOn = startsOn, EndsOn = endsOn, State = state, ScheduledOn = scheduledOn,
            Minutes = minutes
        });
        await _db.SaveChangesAsync();
    }
}

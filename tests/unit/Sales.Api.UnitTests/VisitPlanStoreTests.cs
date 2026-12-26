using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class VisitPlanStoreTests : IAsyncLifetime
{
    private const string Fiona = "manager-fiona";
    private static readonly DateOnly Today = new(2026, 10, 1);
    private static readonly DateOnly CycleStart = new(2026, 10, 5);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private LocationProfileStore _profiles = null!;
    private VisitPlanStore _store = null!;
    private int _large;
    private int _customer;
    private int _shop;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _profiles = new LocationProfileStore(_db);
        var setups = new LocationSetupStore(_db);
        _store = new VisitPlanStore(_db, setups, new VisitDueStore(_db, _clock), _clock);
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        _customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(_customer, "Murphy's Rathdrum", town)).Location!.Id;
        _large = (await _profiles.AddAsync("Large pharmacy"))!.Id;
        await SetProfileAsync(4, 30);
        await setups.SetAsync(
            _customer, _shop, new LocationSetup(null, [_large], null), new LocationSetup(null, [], null));
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_KeepItsOwnVisits_When_TheProfileChanges()
    {
        LocationVisits inherited = await VisitsAsync();
        Assert.Equal((4, 30, VisitPlan.None), (inherited.EveryWeeks, inherited.Minutes, inherited.Own));

        var own = new VisitPlan(2, 45, CycleStart);
        await SetAsync(own);
        await SetProfileAsync(1, 60);

        LocationVisits visits = await VisitsAsync();
        Assert.Equal((2, 45, own), (visits.EveryWeeks, visits.Minutes, visits.Own));
        Assert.Equal((1, 60), (visits.ProfileEveryWeeks?.Value, visits.ProfileMinutes?.Value));
        LocationOverview overview = (await new LocationSetupStore(_db).FindOverviewAsync(_customer, _shop, null))!;
        Assert.Equal((2, 45, own), (overview.Visits.EveryWeeks, overview.Visits.Minutes, overview.Visits.Own));

        LocationVisitPlan row = await _db.LocationVisitPlans.SingleAsync();
        Assert.Equal((Fiona, _clock.GetUtcNow()), (row.ChangedById, row.ChangedAtUtc));
    }

    [Fact]
    public async Task Should_FollowTheProfileForTheRest_When_OnlyOnePartIsSet()
    {
        await SetAsync(new VisitPlan(null, 45, null));
        LocationVisits visits = await VisitsAsync();
        Assert.Equal((4, 45), (visits.EveryWeeks, visits.Minutes));

        // A Cycle Start counts for the profile's frequency too.
        await SetAsync(new VisitPlan(null, null, CycleStart));
        visits = await VisitsAsync();
        Assert.Equal((4, 30, CycleStart), (visits.EveryWeeks, visits.Minutes, visits.Own.CycleStart));

        await SetAsync(VisitPlan.None);
        Assert.Equal(VisitPlan.None, (await VisitsAsync()).Own);
        Assert.Empty(await _db.LocationVisitPlans.ToListAsync());
    }

    [Fact]
    public async Task Should_LeaveOutTheLocation_When_AProfileChangeCannotReachIt()
    {
        await SetAsync(new VisitPlan(2, null, CycleStart));
        Assert.Equal(new LocationProfileImpact(1, 0), await _profiles.PreviewVisitsAsync(_large, 1, 30));
        Assert.Equal(new LocationProfileImpact(1, 1), await _profiles.PreviewVisitsAsync(_large, 1, 60));

        await SetAsync(new VisitPlan(null, 45, null));
        Assert.Equal(new LocationProfileImpact(1, 1), await _profiles.PreviewVisitsAsync(_large, 1, 30));
        Assert.Equal(new LocationProfileImpact(1, 0), await _profiles.PreviewVisitsAsync(_large, 4, 60));

        // Only a Cycle Start leaves both to the profile.
        await SetAsync(new VisitPlan(null, null, CycleStart));
        Assert.Equal(new LocationProfileImpact(1, 1), await _profiles.PreviewVisitsAsync(_large, 1, 30));
    }

    [Fact]
    public async Task Should_SaveNothing_When_SomeoneElseChangedThePlan()
    {
        var first = new VisitPlan(2, 45, CycleStart);
        await SetAsync(first);

        Assert.Equal(
            SetVisitPlanStatus.PlanChanged,
            (await _store.SetAsync(_shop, new VisitPlan(null, 60, null), VisitPlan.None, Fiona)).Status);
        Assert.Equal(first, (await VisitsAsync()).Own);
        // Saving what is there already changes nothing, so it does not matter what was seen.
        Assert.Equal(
            SetVisitPlanStatus.Saved, (await _store.SetAsync(_shop, first, VisitPlan.None, Fiona)).Status);
    }

    [Fact]
    public async Task Should_RefuseTheCycleStart_When_ItIsMissingOrFarAway()
    {
        foreach (DateOnly? day in new DateOnly?[] { null, Today.AddYears(1).AddDays(1), Today.AddYears(-1).AddDays(-1) })
        {
            SetVisitPlanResult refused =
                await _store.SetAsync(_shop, new VisitPlan(2, 45, day), VisitPlan.None, Fiona);
            Assert.Equal(SetVisitPlanStatus.CycleStartNotAllowed, refused.Status);
            Assert.NotNull(refused.Problem);
        }

        Assert.Equal(VisitPlan.None, (await VisitsAsync()).Own);

        // One that was saved long ago can stay while the rest changes.
        await SetAsync(new VisitPlan(2, 45, CycleStart));
        _clock.Advance(TimeSpan.FromDays(800));
        await SetAsync(new VisitPlan(3, 45, CycleStart));
    }

    [Fact]
    public async Task Should_FindNothing_When_TheLocationIsUnknown()
    {
        Assert.Null(await _store.FindAsync(999));
        Assert.Equal(
            SetVisitPlanStatus.LocationNotFound,
            (await _store.SetAsync(999, new VisitPlan(null, 45, null), VisitPlan.None, Fiona)).Status);
    }

    private async Task<LocationVisits> VisitsAsync() => (await _store.FindAsync(_shop))!.Visits;

    private async Task SetAsync(VisitPlan plan) =>
        Assert.Equal(
            SetVisitPlanStatus.Saved,
            (await _store.SetAsync(_shop, plan, (await VisitsAsync()).Own, Fiona)).Status);

    private async Task SetProfileAsync(int everyWeeks, int minutes) =>
        Assert.Equal(ChangeLocationProfileStatus.Saved, await _profiles.SetVisitsAsync(
            _large, everyWeeks, minutes, (await _profiles.PreviewVisitsAsync(_large, everyWeeks, minutes))!));
}

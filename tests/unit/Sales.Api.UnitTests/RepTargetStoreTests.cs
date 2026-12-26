using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Targets;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class RepTargetStoreTests : IAsyncLifetime
{
    private const string Fiona = "manager-fiona";
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", "aoife@example.com");
    private static readonly StaffMember Colm = new("rep-colm", "Colm", "colm@example.com");
    private static readonly StaffMember Niamh = new("rep-niamh", "Niamh", "niamh@example.com");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 8, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private ManagedAreaStore _areas = null!;
    private CoverageStore _coverage = null!;
    private RepTargetStore _store = null!;
    private int _leinster, _rathdrum, _cobh, _prospectShop;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        var reps = new RepStore(_db);
        _areas = new ManagedAreaStore(_db);
        _coverage = new CoverageStore(_db, geography, reps, _clock);
        _store = new RepTargetStore(_db, new TargetRepFilter(_db, _areas), reps, new BusinessCalendar(_clock), _clock);

        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        var prospect = new Customer
        {
            Name = "Future Pharmacy", NormalizedName = "FUTURE PHARMACY", IsProspect = true
        };
        _db.Customers.Add(prospect);
        await _db.SaveChangesAsync();

        _leinster = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int wicklow = (await geography.AddAsync("Wicklow", _leinster, null)).Place!.Id;
        int rathdrumTown = (await geography.AddAsync("Rathdrum", _leinster, wicklow)).Place!.Id;

        int munster = (await geography.AddAsync("Munster", null, null)).Place!.Id;
        int cork = (await geography.AddAsync("Cork", munster, null)).Place!.Id;
        int cobhTown = (await geography.AddAsync("Cobh", munster, cork)).Place!.Id;

        _rathdrum = (await customers.AddLocationAsync(customer, "Rathdrum shop", rathdrumTown)).Location!.Id;
        _cobh = (await customers.AddLocationAsync(customer, "Cobh shop", cobhTown)).Location!.Id;
        var prospectLocation = new Location
        {
            CustomerId = prospect.Id,
            Name = "Prospect shop",
            NormalizedName = "PROSPECT SHOP",
            TownId = rathdrumTown
        };
        _db.Locations.Add(prospectLocation);
        await _db.SaveChangesAsync();
        _prospectShop = prospectLocation.Id;

        Assert.Equal(AssignStatus.Assigned,
            await _coverage.AssignAsync(new PlaceKey(CoverageLevel.Location, _rathdrum), Aoife, Fiona, [new ExpectedMove(null, 1)]));
        Assert.Equal(AssignStatus.Assigned,
            await _coverage.AssignAsync(new PlaceKey(CoverageLevel.Location, _cobh), Colm, Fiona, [new ExpectedMove(null, 1)]));
        Assert.Equal(AssignStatus.Assigned,
            await _coverage.AssignAsync(new PlaceKey(CoverageLevel.Location, _prospectShop), Niamh, Fiona, [new ExpectedMove(null, 1)]));
        Assert.True(await _areas.SetAsync(Fiona, [new PlaceKey(CoverageLevel.Region, _leinster)]));
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public void Should_ParseAndStepPeriodsAcrossYearBoundaries()
    {
        Assert.True(TargetPeriod.TryParse("2026-Q4", out TargetPeriod q4));
        Assert.Equal("Q4 2026", q4.Title);
        Assert.Equal(new DateOnly(2026, 10, 1), q4.StartsOn);
        Assert.Equal(new DateOnly(2026, 12, 31), q4.EndsOn);
        Assert.Equal("2026-Q3", q4.Previous()!.Value.Code);
        Assert.Equal("2027-Q1", q4.Next()!.Value.Code);
        Assert.Equal("2026-10", q4.ToMonth(new DateOnly(2026, 10, 8)).Code);
        Assert.Equal("2026-10", q4.ToMonth(new DateOnly(2027, 1, 5)).Code);

        Assert.True(TargetPeriod.TryParse("2026-01", out TargetPeriod jan));
        Assert.Equal("January 2026", jan.Title);
        Assert.Equal("2025-12", jan.Previous()!.Value.Code);
        Assert.Equal("2026-02", jan.Next()!.Value.Code);
        Assert.Equal("2026-Q1", jan.ToQuarter().Code);

        Assert.False(TargetPeriod.TryParse("2026-Q5", out _));
        Assert.False(TargetPeriod.TryParse("2026-13", out _));
        Assert.False(TargetPeriod.TryParse("1999-Q4", out _));
        Assert.False(TargetPeriod.TryParse("bad", out _));
    }

    [Fact]
    public void Should_RejectZeroAndNegativeTargets_BecauseBlankIsNotZero()
    {
        Assert.False(TargetRules.IsValidValueTarget(0m));
        Assert.False(TargetRules.IsValidValueTarget(-10m));
        Assert.False(TargetRules.IsValidValueTarget(10.123m));
        Assert.True(TargetRules.IsValidValueTarget(0.01m));
        Assert.True(TargetRules.IsValidValueTarget(40000m));

        Assert.False(TargetRules.IsValidUnitsTarget(0m));
        Assert.False(TargetRules.IsValidUnitsTarget(-1m));
        Assert.False(TargetRules.IsValidUnitsTarget(1.1234m));
        Assert.True(TargetRules.IsValidUnitsTarget(12.5m));
    }

    [Fact]
    public async Task Should_StoreNoRowForBlankReps_AndRemoveRowWhenCleared()
    {
        StaffMember[] allReps = [Aoife, Colm, Niamh];
        TargetPeriod q4 = new(TargetPeriodKind.Quarter, 2026, 4);

        SavedRepTargets? saved = await _store.SaveAsync(Fiona, allReps, q4,
        [
            new RepTargetEntry(Aoife.Id, 40000m, null),
            new RepTargetEntry(Colm.Id, null, 250m),
            new RepTargetEntry(Niamh.Id, null, null)
        ]);
        Assert.Equal(new SavedRepTargets("2026-Q4", 2, 0), saved);
        Assert.Equal(2, await _db.RepTargets.CountAsync());
        Assert.False(await _db.RepTargets.AnyAsync(t => t.RepId == Niamh.Id));

        // Clearing Aoife removes her row rather than storing zero.
        SavedRepTargets? cleared = await _store.SaveAsync(Fiona, allReps, q4,
        [
            new RepTargetEntry(Aoife.Id, null, null),
            new RepTargetEntry(Colm.Id, 15000m, 300m)
        ]);
        Assert.Equal(new SavedRepTargets("2026-Q4", 1, 1), cleared);
        Assert.Single(await _db.RepTargets.ToListAsync());
        Assert.False(await _db.RepTargets.AnyAsync(t => t.RepId == Aoife.Id));
    }

    [Fact]
    public async Task Should_ScopeRepsToOpenNonProspectLocationsInManagerArea()
    {
        StaffMember[] allReps = [Aoife, Colm, Niamh];
        TargetPeriod q4 = new(TargetPeriodKind.Quarter, 2026, 4);

        RepTargetSheet myArea = await _store.ReadSheetAsync(Fiona, allReps, q4, everywhere: false);
        Assert.Equal([Aoife.Id], myArea.Reps.Select(r => r.RepId));

        RepTargetSheet everywhere = await _store.ReadSheetAsync(Fiona, allReps, q4, everywhere: true);
        Assert.Equal([Aoife.Id, Colm.Id, Niamh.Id], everywhere.Reps.Select(r => r.RepId));

        // Saving in My area leaves Colm's target intact.
        await _store.SaveAsync(Fiona, allReps, q4, [new RepTargetEntry(Colm.Id, 20000m, null)]);
        await _store.SaveAsync(Fiona, allReps, q4, [new RepTargetEntry(Aoife.Id, 30000m, null)]);
        Assert.Equal(20000m, (await _db.RepTargets.SingleAsync(t => t.RepId == Colm.Id)).ValueTarget);
        Assert.Equal(30000m, (await _db.RepTargets.SingleAsync(t => t.RepId == Aoife.Id)).ValueTarget);
    }

    [Fact]
    public async Task Should_CarryForwardPriorTargetsAndKeepBlanksBlank()
    {
        StaffMember[] allReps = [Aoife, Colm];
        TargetPeriod q3 = new(TargetPeriodKind.Quarter, 2026, 3);
        TargetPeriod q4 = new(TargetPeriodKind.Quarter, 2026, 4);

        CarryForwardResult empty = await _store.CarryForwardAsync(Fiona, allReps, q4, [Aoife.Id, Colm.Id], everywhere: true);
        Assert.Equal(CarryForwardStatus.NoPriorTargets, empty.Status);

        await _store.SaveAsync(Fiona, allReps, q3,
        [
            new RepTargetEntry(Aoife.Id, 35000m, 100m),
            new RepTargetEntry(Colm.Id, null, null)
        ]);
        // Existing target on Colm in Q4 should be cleared when carrying forward since Colm was blank in Q3.
        await _store.SaveAsync(Fiona, allReps, q4, [new RepTargetEntry(Colm.Id, 9000m, null)]);

        CarryForwardResult copied = await _store.CarryForwardAsync(Fiona, allReps, q4, [Aoife.Id, Colm.Id], everywhere: true);
        Assert.Equal(CarryForwardStatus.Copied, copied.Status);
        Assert.Equal("2026-Q3", copied.FromPeriodCode);
        Assert.Equal("Q3 2026", copied.FromPeriodTitle);
        Assert.Equal(1, copied.CopiedCount);

        RepTarget aoifeQ4 = await _db.RepTargets.SingleAsync(t => t.RepId == Aoife.Id && t.PeriodNumber == 4);
        Assert.Equal(35000m, aoifeQ4.ValueTarget);
        Assert.Equal(100m, aoifeQ4.UnitsTarget);
        Assert.False(await _db.RepTargets.AnyAsync(t => t.RepId == Colm.Id && t.PeriodNumber == 4));
    }

    [Fact]
    public async Task Should_ReturnNullOrUnknownRep_When_RepIdIsNotCurrent()
    {
        TargetPeriod q4 = new(TargetPeriodKind.Quarter, 2026, 4);
        Assert.Null(await _store.SaveAsync(Fiona, [Aoife], q4, [new RepTargetEntry("unknown-rep", 1000m, null)]));
        Assert.Equal(
            CarryForwardStatus.UnknownRep,
            (await _store.CarryForwardAsync(Fiona, [Aoife], q4, ["unknown-rep"], everywhere: false)).Status);
    }
}

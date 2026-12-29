using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Targets;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class LocationTargetStoreTests : IAsyncLifetime
{
    private const string Fiona = "manager-fiona";
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", "aoife@example.com");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2027, 4, 8, 9, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private LocationTargetStore _store = null!;
    private int _headOffice, _airport, _wholesale, _wholesaleBranch, _prospectLocation;
    private int[] _branches = [];

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        var reps = new RepStore(_db);
        var areas = new ManagedAreaStore(_db);
        var coverage = new CoverageStore(_db, geography, reps, _clock);
        _store = new LocationTargetStore(_db, areas, new BusinessCalendar(_clock), _clock);

        int leinster = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int dublin = (await geography.AddAsync("Dublin", leinster, null)).Place!.Id;
        int town = (await geography.AddAsync("Dublin City", leinster, dublin)).Place!.Id;

        var customers = new CustomerStore(_db);
        int hickeys = (await customers.AddAsync("Hickey's"))!.Id;
        _headOffice = (await customers.AddLocationAsync(hickeys, "Hickey's Head Office", town)).Location!.Id;
        _airport = (await customers.AddLocationAsync(hickeys, "Hickey's Airport", town)).Location!.Id;
        _wholesale = (await customers.AddLocationAsync(hickeys, "Hickey's Wholesale", town)).Location!.Id;

        List<int> branchIds = [];
        for (int i = 1; i <= 12; i++)
        {
            int id = (await customers.AddLocationAsync(hickeys, $"Hickey's Branch {i:D2}", town)).Location!.Id;
            await _db.Locations.Where(l => l.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.MasterLocationId, _headOffice));
            branchIds.Add(id);
        }

        _branches = [.. branchIds];

        _wholesaleBranch = (await customers.AddLocationAsync(hickeys, "Hickey's Wholesale Depot", town)).Location!.Id;
        await _db.Locations.Where(l => l.Id == _wholesaleBranch)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.MasterLocationId, _wholesale));

        var prospect = new Customer
        {
            Name = "Future Hickey", NormalizedName = "FUTURE HICKEY", IsProspect = true
        };
        _db.Customers.Add(prospect);
        await _db.SaveChangesAsync();
        var prospectLoc = new Location
        {
            CustomerId = prospect.Id,
            Name = "Prospect Pharmacy",
            NormalizedName = "PROSPECT PHARMACY",
            TownId = town
        };
        _db.Locations.Add(prospectLoc);
        await _db.SaveChangesAsync();
        _prospectLocation = prospectLoc.Id;

        await coverage.AssignAsync(new PlaceKey(CoverageLevel.Location, _headOffice), Aoife, Fiona, [new ExpectedMove(null, 1)]);
        Assert.True(await areas.SetAsync(Fiona, [new PlaceKey(CoverageLevel.Region, leinster)]));
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_RollUpTwelveBranchesToMaster_WithoutAggregatingCustomerLocations()
    {
        TargetPeriod q2 = new(TargetPeriodKind.Quarter, 2027, 2);

        List<LocationTargetEntry> chainEntries =
        [
            .. _branches.Select(id => new LocationTargetEntry(id, 10000m, 50m))
        ];
        SaveLocationTargetsResult savedChain = await _store.SaveAsync(Fiona, _headOffice, q2, chainEntries);
        Assert.Equal(SaveLocationTargetsStatus.Saved, savedChain.Status);
        Assert.Equal(12, savedChain.Saved!.SavedCount);

        // Unrelated standalone location & separate Master chain under the SAME Customer ("Hickey's").
        await _store.SaveAsync(Fiona, _airport, q2, [new LocationTargetEntry(_airport, 50000m, 100m)]);
        await _store.SaveAsync(Fiona, _wholesale, q2, [new LocationTargetEntry(_wholesaleBranch, 30000m, 80m)]);

        LocationTargetDetails details = (await _store.ReadAsync(_headOffice, q2))!;
        Assert.NotNull(details.Chain);
        Assert.Equal(12, details.Chain.OpenBranchCount);
        Assert.Equal(12, details.Chain.BranchesWithValue);
        Assert.Equal(120000m, details.Chain.ChainValueTotal);
        Assert.Equal(600m, details.Chain.ChainUnitsTotal);

        LocationTargetPage page = (await _store.ListAsync(Fiona, q2, "Hickey", everywhere: false, onlyTargeted: false, null))!;
        LocationTargetListItem headOfficeItem = page.Items.Single(i => i.LocationId == _headOffice);
        Assert.Equal(120000m, headOfficeItem.ChainValueRollUp);
        Assert.Equal(600m, headOfficeItem.ChainUnitsRollUp);
        Assert.Equal(12, headOfficeItem.TargetedBranchCount);

        LocationTargetListItem airportItem = page.Items.Single(i => i.LocationId == _airport);
        Assert.Equal(50000m, airportItem.OwnValueTarget);
        Assert.Null(airportItem.ChainValueRollUp);

        LocationTargetListItem wholesaleItem = page.Items.Single(i => i.LocationId == _wholesale);
        Assert.Equal(30000m, wholesaleItem.ChainValueRollUp);
    }

    [Fact]
    public async Task Should_KeepBlankAsNoRow_ExcludeProspects_AndBlockUnrelatedMemberIds()
    {
        TargetPeriod q2 = new(TargetPeriodKind.Quarter, 2027, 2);

        // Saving unrelated location through Head Office is rejected.
        Assert.Equal(
            SaveLocationTargetsStatus.InvalidMemberLocation,
            (await _store.SaveAsync(Fiona, _headOffice, q2, [new LocationTargetEntry(_airport, 1000m, null)])).Status);

        // Prospect locations are invisible everywhere.
        Assert.Null(await _store.ReadAsync(_prospectLocation, q2));
        Assert.Equal(
            SaveLocationTargetsStatus.NotFound,
            (await _store.SaveAsync(Fiona, _prospectLocation, q2, [new LocationTargetEntry(_prospectLocation, 1000m, null)])).Status);
        LocationTargetPage list = (await _store.ListAsync(Fiona, q2, "Prospect", everywhere: true, onlyTargeted: false, null))!;
        Assert.Empty(list.Items);

        // Blank deletes row.
        await _store.SaveAsync(Fiona, _airport, q2, [new LocationTargetEntry(_airport, 5000m, null)]);
        Assert.Equal(1, await _db.LocationTargets.CountAsync(t => t.LocationId == _airport));
        SaveLocationTargetsResult cleared = await _store.SaveAsync(Fiona, _airport, q2, [new LocationTargetEntry(_airport, null, null)]);
        Assert.Equal(1, cleared.Saved!.ClearedCount);
        Assert.Equal(0, await _db.LocationTargets.CountAsync(t => t.LocationId == _airport));
    }

    [Fact]
    public async Task Should_CarryForwardChainTargetsAndKeepBlanksBlank()
    {
        TargetPeriod q2 = new(TargetPeriodKind.Quarter, 2027, 2);
        TargetPeriod q3 = new(TargetPeriodKind.Quarter, 2027, 3);

        await _store.SaveAsync(Fiona, _headOffice, q2,
        [
            new LocationTargetEntry(_branches[0], 10000m, null),
            new LocationTargetEntry(_branches[1], 15000m, 25m)
        ]);
        await _store.SaveAsync(Fiona, _headOffice, q3, [new LocationTargetEntry(_branches[2], 9000m, null)]);

        CarryForwardLocationResult copied = await _store.CarryForwardAsync(Fiona, _headOffice, q3);
        Assert.Equal(CarryForwardLocationStatus.Copied, copied.Status);
        Assert.Equal(2, copied.CopiedCount);
        Assert.Equal(2, await _db.LocationTargets.CountAsync(t => t.PeriodNumber == 3 && _branches.Contains(t.LocationId)));
        Assert.False(await _db.LocationTargets.AnyAsync(t => t.LocationId == _branches[2] && t.PeriodNumber == 3));
    }

    [Fact]
    public async Task Should_FilterByAreaSearchOnlyTargetedAndCursor_When_ListingLocationTargets()
    {
        var geography = new GeographyStore(_db);
        int munster = (await geography.AddAsync("Munster", null, null)).Place!.Id;
        int cork = (await geography.AddAsync("Cork", munster, null)).Place!.Id;
        int corkCity = (await geography.AddAsync("Cork City", munster, cork)).Place!.Id;
        int customerId = await _db.Locations.Where(l => l.Id == _headOffice).Select(l => l.CustomerId).SingleAsync();
        int outsideLoc = (await new CustomerStore(_db).AddLocationAsync(customerId, "Hickey's Cork", corkCity)).Location!.Id;

        TargetPeriod q2 = new(TargetPeriodKind.Quarter, 2027, 2);
        await _store.SaveAsync(Fiona, _headOffice, q2, [new LocationTargetEntry(_branches[0], 10000m, null)]);
        await _store.SaveAsync(Fiona, _airport, q2, [new LocationTargetEntry(_airport, 20000m, null)]);

        LocationTargetPage scoped = (await _store.ListAsync(Fiona, q2, "Hickey", everywhere: false, onlyTargeted: false, null))!;
        Assert.DoesNotContain(scoped.Items, item => item.LocationId == outsideLoc);

        LocationTargetPage all = (await _store.ListAsync(Fiona, q2, "Hickey", everywhere: true, onlyTargeted: false, null))!;
        Assert.Contains(all.Items, item => item.LocationId == outsideLoc);

        LocationTargetPage multiWord = (await _store.ListAsync(Fiona, q2, "Hickey Airport", everywhere: false, onlyTargeted: false, null))!;
        Assert.Equal(_airport, Assert.Single(multiWord.Items).LocationId);

        LocationTargetPage targeted = (await _store.ListAsync(Fiona, q2, "Hickey", everywhere: false, onlyTargeted: true, null))!;
        Assert.Contains(targeted.Items, item => item.LocationId == _headOffice);
        Assert.Contains(targeted.Items, item => item.LocationId == _airport);
        Assert.DoesNotContain(targeted.Items, item => item.LocationId == _wholesale);

        int firstId = targeted.Items[0].LocationId;
        LocationTargetPage afterFirst = (await _store.ListAsync(Fiona, q2, "Hickey", everywhere: false, onlyTargeted: true, firstId))!;
        Assert.DoesNotContain(afterFirst.Items, item => item.LocationId == firstId);
        Assert.Null(await _store.ListAsync(Fiona, q2, "Hickey", everywhere: false, onlyTargeted: true, 999999));
    }

    [Fact]
    public async Task Should_IncludeClosedBranchCountAndPriorTargets_When_ReadingLocationTargetDetails()
    {
        TargetPeriod q1 = new(TargetPeriodKind.Quarter, 2027, 1);
        TargetPeriod q2 = new(TargetPeriodKind.Quarter, 2027, 2);

        await _store.SaveAsync(Fiona, _headOffice, q1,
        [
            new LocationTargetEntry(_headOffice, 5000m, null),
            new LocationTargetEntry(_branches[0], 10000m, 20m)
        ]);
        await _store.SaveAsync(Fiona, _headOffice, q2, [new LocationTargetEntry(_branches[1], 12000m, null)]);

        _db.PermanentClosures.Add(new PermanentClosure
        {
            LocationId = _branches[^1], ClosedById = Fiona, ClosedAtUtc = _clock.GetUtcNow()
        });
        await _db.SaveChangesAsync();

        LocationTargetDetails details = (await _store.ReadAsync(_headOffice, q2))!;
        Assert.NotNull(details.Chain);
        Assert.Equal(11, details.Chain.OpenBranchCount);
        Assert.Equal(1, details.Chain.ClosedBranchCount);
        Assert.Equal(5000m, details.PriorOwnValueTarget);
        Assert.Equal(2, details.PriorTargetCount);
        Assert.Equal(1, details.ExistingTargetCount);
        Assert.True(details.CanCarryForward);
        Assert.Null(await _store.ReadAsync(999999, q2));
    }
}

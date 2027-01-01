using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class SnapshotStoreTests : IAsyncLifetime
{
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);
    private static readonly DateTimeOffset Morning = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly SqlCaptureInterceptor _sql = new();
    private readonly FakeTimeProvider _clock = new(Morning);
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private BusinessCalendar _calendar = null!;
    private GeographyStore _geography = null!;
    private RepStore _reps = null!;
    private CoverageStore _coverage = null!;
    private RepProductStore _repProducts = null!;
    private DraftOrderStore _orders = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext(_sql);
        _calendar = new BusinessCalendar(_clock);
        _geography = new GeographyStore(_db);
        _reps = new RepStore(_db);
        _coverage = new CoverageStore(_db, _geography, _reps, _clock);
        _repProducts = new RepProductStore(_db, _clock);
        _orders = new DraftOrderStore(_db, _coverage, _repProducts, TestCutOff.At(17, _clock), _clock);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_PersistSnapshotWithLocationsHistoryLowStockProfilesChainsAndReplacements_When_TakingSnapshot()
    {
        int town = await _geography.AddTownAsync("Arklow");
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int master = (await customers.AddLocationAsync(customer, "Master HQ", town)).Location!.Id;
        int branchOne = (await customers.AddLocationAsync(customer, "Branch 1", town)).Location!.Id;
        int branchTwo = (await customers.AddLocationAsync(customer, "Branch 2", town)).Location!.Id;
        int shopA = (await customers.AddLocationAsync(customer, "Shop A", town)).Location!.Id;
        int shopB = (await customers.AddLocationAsync(customer, "Shop B", town)).Location!.Id;
        int shopC = (await customers.AddLocationAsync(customer, "Shop C", town)).Location!.Id;

        await _db.Locations.Where(l => l.Id == branchOne || l.Id == branchTwo)
            .ExecuteUpdateAsync(l => l.SetProperty(row => row.MasterLocationId, master));
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Town, town), Colm, "manager", [new ExpectedMove(null, 6)]));

        var catalog = new CatalogStore(_db, _clock);
        var productStore = new ProductStore(_db, _clock);
        Guid leaving = (await catalog.TryAddAsync("OLD-1", "Old Balm", 10m)).Item!.Id;
        Guid replacement = (await catalog.TryAddAsync("NEW-1", "New Balm", 10m)).Item!.Id;
        Guid restricted = (await catalog.TryAddAsync("RES-1", "Restricted Balm", 10m)).Item!.Id;
        await _db.CatalogItems.Where(item => item.Id == leaving)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.Discontinuing));
        var group = new RestrictionGroup { Name = "Private", NormalizedName = "PRIVATE" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await productStore.SetRestrictionGroupAsync(restricted, group.Id);

        _db.ProductReplacements.AddRange(
            new ProductReplacement { ProductId = leaving, ReplacementId = replacement },
            new ProductReplacement { ProductId = leaving, ReplacementId = restricted });

        int rangeId = (await new ProductRangeStore(_db)
            .CreateAsync("Core Range", new HashSet<Guid> { replacement, restricted })).Range!.Id;
        _db.AgreedRanges.Add(new AgreedRange { MasterLocationId = master, RangeId = rangeId, AgreedAtUtc = Morning });
        _db.MultiBranchOrders.Add(new MultiBranchOrder
        {
            MasterLocationId = master, RepId = Colm.Id, StartedAtUtc = Morning
        });

        var profiles = new LocationProfileStore(_db);
        int sharedProfile = (await profiles.AddAsync("Standard"))!.Id;
        int otherProfile = (await profiles.AddAsync("Express"))!.Id;
        _db.LocationProfileLinks.AddRange(
            new LocationProfileLink { LocationId = shopA, ProfileId = sharedProfile },
            new LocationProfileLink { LocationId = shopB, ProfileId = sharedProfile },
            new LocationProfileLink { LocationId = shopC, ProfileId = sharedProfile },
            new LocationProfileLink { LocationId = shopC, ProfileId = otherProfile });
        _db.LocationProfileThresholds.AddRange(
            new LocationProfileThreshold { ProfileId = sharedProfile, ProductId = replacement, Threshold = 3 },
            new LocationProfileThreshold { ProfileId = otherProfile, ProductId = replacement, Threshold = 7 },
            new LocationProfileThreshold
            {
                ProfileId = otherProfile, ProductId = leaving, Threshold = 9, Unit = UnitOfMeasure.Litre
            });

        DateOnly today = _calendar.Today;
        _db.VisitDues.Add(new VisitDue
        {
            LocationId = shopA, StartsOn = today.AddDays(-1), EndsOn = today.AddDays(5),
            State = VisitDueState.Open, InheritedFromId = Colm.Id
        });

        for (int i = 0; i < 4; i++)
            _db.Calls.Add(new Call
            {
                SubmissionId = Guid.NewGuid(), LocationId = shopA, RepId = Colm.Id,
                Channel = CallChannel.InPerson, CapturedAtUtc = Morning.AddMinutes(i)
            });

        for (int i = 0; i < 6; i++)
            _db.LocationOrders.Add(new LocationOrder
            {
                LocationId = shopA, RepId = Colm.Id, State = LocationOrderState.Pending,
                CapturedAtUtc = Morning.AddMinutes(i), SubmittedAtUtc = Morning.AddMinutes(i),
                Lines = [new LocationOrderLine { ProductId = replacement, Quantity = 1m, UnitPrice = 10m }]
            });

        await _db.SaveChangesAsync();

        _sql.Commands.Clear();
        SnapshotContent content = await CreateSnapshotStore().TakeAsync(Colm);

        int oneChain = _sql.Commands.Count;
        Assert.Single(_sql.Commands, sql => sql.Contains("LocationProfileThresholds"));
        string replacements = Assert.Single(_sql.Commands, sql => sql.Contains("ProductReplacements"));
        Assert.Contains("ProductId", replacements.Split("WHERE").Last());
        Assert.Contains("WHERE", replacements);
        RepSnapshot persisted = await _db.RepSnapshots.AsNoTracking().SingleAsync(s => s.Id == content.Id);
        Assert.Equal(Colm.Id, persisted.RepId);
        Assert.NotNull(persisted.Prices);
        Assert.Equal(content.Locations.Select(location => location.Match.Id), persisted.LocationIds);

        Dictionary<int, SnapshotLocation> byId = content.Locations.ToDictionary(location => location.Match.Id);
        SnapshotLocation locA = byId[shopA];
        Assert.Equal(SnapshotStore.RecentCalls, locA.RecentCalls.Count);
        Assert.Equal(SnapshotStore.RecentOrders, locA.RecentOrders.Count);
        Assert.Single(locA.VisitsDue);

        Assert.NotNull(locA.LowStock);
        Assert.Equal(locA.LowStock, byId[shopB].LowStock);
        Assert.NotEqual(locA.LowStock, byId[shopC].LowStock);

        Assert.Equal(3m, Assert.Single(content.LowStockLevels[locA.LowStock.Value]).Level);
        Assert.Equal(7m, Assert.Single(content.LowStockLevels[byId[shopC].LowStock!.Value]).Level);

        SnapshotChain chain = byId[master].Chain!;
        Assert.Equal(2, chain.Branches.Count);
        Assert.True(chain.IsOrderStarted);
        SnapshotRange range = Assert.Single(chain.AgreedRanges);
        Assert.Equal([replacement], range.ProductIds);
        Assert.Equal([rangeId], byId[branchOne].AgreedRangeIds);
        Assert.Equal([rangeId], byId[branchTwo].AgreedRangeIds);
        Assert.Empty(byId[master].AgreedRangeIds);
        Assert.Empty(byId[shopA].AgreedRangeIds);
        Assert.Equal(range, Assert.Single(content.AgreedRanges));

        ReplacedProduct keptReplacement = Assert.Single(content.Replacements);
        Assert.Equal((leaving, replacement), (keptReplacement.ProductId, keptReplacement.ReplacementId));

        await _db.Locations.Where(l => l.Id == shopB)
            .ExecuteUpdateAsync(l => l.SetProperty(row => row.MasterLocationId, shopA));
        _db.AgreedRanges.Add(new AgreedRange { MasterLocationId = shopA, RangeId = rangeId, AgreedAtUtc = Morning });
        await _db.SaveChangesAsync();
        _sql.Commands.Clear();
        SnapshotContent expanded = await CreateSnapshotStore().TakeAsync(Colm);
        Assert.Equal(oneChain, _sql.Commands.Count);
        SnapshotChain second = expanded.Locations.Single(l => l.Match.Id == shopA).Chain!;
        Assert.Equal(shopB, Assert.Single(second.Branches).Id);
        Assert.False(second.IsOrderStarted);
        Assert.Equal([replacement], Assert.Single(second.AgreedRanges).ProductIds);
        Assert.Equal(2, expanded.Locations.Single(l => l.Match.Id == master).Chain!.Branches.Count);
    }

    [Fact]
    public async Task Should_GiveALocationItsOwnLevels_When_ItHasAThresholdOfItsOwn()
    {
        int town = await _geography.AddTownAsync("Arklow");
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int[] shops = new int[4];
        for (int i = 0; i < shops.Length; i++)
            shops[i] = (await customers.AddLocationAsync(customer, $"Shop {i}", town)).Location!.Id;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Town, town), Colm, "manager", [new ExpectedMove(null, shops.Length)]));
        var catalog = new CatalogStore(_db, _clock);
        Guid balm = (await catalog.TryAddAsync("LOW-1", "Balm", 1m)).Item!.Id;
        Guid soap = (await catalog.TryAddAsync("LOW-2", "Soap", 1m)).Item!.Id;
        int profile = (await new LocationProfileStore(_db).AddAsync("Standard"))!.Id;
        _db.LocationProfileThresholds.AddRange(
            new LocationProfileThreshold { ProfileId = profile, ProductId = balm, Threshold = 6 },
            new LocationProfileThreshold { ProfileId = profile, ProductId = soap, Threshold = 3 });

        // The first two only follow the profile, the third has it too, and the last has no profile at all.
        _db.LocationProfileLinks.AddRange(
            shops[..3].Select(shop => new LocationProfileLink { LocationId = shop, ProfileId = profile }));
        _db.LocationThresholds.AddRange(
            new LocationThreshold { LocationId = shops[2], ProductId = balm, Threshold = 2 },
            new LocationThreshold { LocationId = shops[2], ProductId = soap, Threshold = 9, Unit = UnitOfMeasure.Litre },
            new LocationThreshold { LocationId = shops[3], ProductId = soap, Threshold = 4 });
        await _db.SaveChangesAsync();

        SnapshotContent content = await CreateSnapshotStore().TakeAsync(Colm);

        Dictionary<int, int?> groups = content.Locations.ToDictionary(shop => shop.Match.Id, shop => shop.LowStock);
        Assert.Equal(groups[shops[0]], groups[shops[1]]);
        Assert.Equal((6m, 3m), LevelsAt(shops[0]));
        Assert.Equal((2m, 3m), LevelsAt(shops[2]));
        Assert.Equal((null, 4m), LevelsAt(shops[3]));

        (decimal? Balm, decimal? Soap) LevelsAt(int shop)
        {
            IReadOnlyList<LowStockLevel> levels = content.LowStockLevels[groups[shop]!.Value];
            return (levels.SingleOrDefault(level => level.ProductId == balm)?.Level,
                levels.SingleOrDefault(level => level.ProductId == soap)?.Level);
        }
    }

    [Fact]
    public async Task Should_SayWhatTheOrderPadCanBeNarrowedTo_When_TheRepIsASpecialist()
    {
        int arklow = await _geography.AddTownAsync("Arklow");
        County wicklow = await _db.Counties.AsNoTracking().SingleAsync();
        int bray = (await _geography.AddAsync("Bray", wicklow.RegionId, wicklow.Id)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        int here = (await customers.AddLocationAsync(customer, "Shop here", arklow)).Location!.Id;
        int there = (await customers.AddLocationAsync(customer, "Shop there", bray)).Location!.Id;
        foreach (int town in new[] { arklow, bray })
            Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
                new PlaceKey(CoverageLevel.Town, town), Colm, "manager", [new ExpectedMove(null, 1)]));

        Brand first = new() { Name = "Aveda", NormalizedName = "AVEDA" };
        Brand second = new() { Name = "Zest", NormalizedName = "ZEST" };
        Brand hidden = new() { Name = "Hidden", NormalizedName = "HIDDEN" };
        Brand ended = new() { Name = "Ended", NormalizedName = "ENDED" };
        _db.Brands.AddRange(first, second, hidden, ended);
        var group = new RestrictionGroup { Name = "Private", NormalizedName = "PRIVATE" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();

        var catalog = new CatalogStore(_db, _clock);
        Guid balm = (await catalog.TryAddAsync("PAD-1", "Balm", 1m)).Item!.Id;
        Guid soap = (await catalog.TryAddAsync("PAD-2", "Soap", 1m)).Item!.Id;
        Guid secret = (await catalog.TryAddAsync("PAD-3", "Secret", 1m)).Item!.Id;
        await _db.CatalogItems.Where(item => item.Id == balm)
            .ExecuteUpdateAsync(item => item.SetProperty(row => row.PrimaryBrandId, first.Id));
        await _db.CatalogItems.Where(item => item.Id == soap)
            .ExecuteUpdateAsync(item => item.SetProperty(row => row.PrimaryBrandId, ended.Id));
        await _db.CatalogItems.Where(item => item.Id == secret)
            .ExecuteUpdateAsync(item => item.SetProperty(row => row.PrimaryBrandId, hidden.Id));
        await new ProductStore(_db, _clock).SetRestrictionGroupAsync(secret, group.Id);
        _db.AlternativeBrands.Add(new AlternativeBrand { ProductId = balm, BrandId = second.Id });
        var ranges = new ProductRangeStore(_db);
        int everyday = (await ranges.CreateAsync("Everyday", new HashSet<Guid> { balm, soap })).Range!.Id;
        int old = (await ranges.CreateAsync("Old", new HashSet<Guid> { balm })).Range!.Id;
        await _db.ProductRanges.Where(range => range.Id == old)
            .ExecuteUpdateAsync(range => range.SetProperty(row => row.IsArchived, true));

        // Two groups match the same shop for one brand, and one brand is for the other town only.
        _db.SpecialistAssignments.AddRange(
            new SpecialistAssignment
            {
                RepId = Colm.Id, AssignedAtUtc = Morning, AssignedById = "manager",
                Groups =
                [
                    new SpecialistScopeGroup { BrandId = second.Id, TownId = arklow },
                    new SpecialistScopeGroup { BrandId = second.Id, CustomerId = customer },
                    new SpecialistScopeGroup { BrandId = first.Id, TownId = arklow },
                    new SpecialistScopeGroup { BrandId = hidden.Id, TownId = arklow }
                ]
            },
            new SpecialistAssignment
            {
                RepId = Colm.Id, AssignedAtUtc = Morning.AddDays(-2), AssignedById = "manager",
                EndedAtUtc = Morning.AddDays(-1), Groups = [new SpecialistScopeGroup { BrandId = ended.Id, TownId = arklow }]
            });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        SnapshotContent content = await CreateSnapshotStore().TakeAsync(Colm);

        Dictionary<Guid, CountableProduct> products = content.Products.ToDictionary(product => product.Id);
        Assert.Equal([everyday], products[balm].RangeIds);
        Assert.Equal([everyday], products[soap].RangeIds);
        Assert.Equal([first.Id, second.Id], products[balm].SpecialistBrandIds.Order());
        Assert.Empty(products[soap].SpecialistBrandIds);
        Assert.Equal(["Aveda", "Zest"], content.SpecialistBrands.Select(brand => brand.Name).Order());
        Assert.Equal([first.Id, second.Id], content.Locations.Single(shop => shop.Match.Id == here).SpecialistBrandIds);
        Assert.Equal([second.Id], content.Locations.Single(shop => shop.Match.Id == there).SpecialistBrandIds);
    }

    [Fact]
    public async Task Should_SkipReplacementRead_When_NoProductsAreLeaving()
    {
        await _db.CatalogItems.ExecuteUpdateAsync(items =>
            items.SetProperty(item => item.MarkedAs, ProductAvailability.Active));
        _sql.Commands.Clear();
        SnapshotContent snapshot = await CreateSnapshotStore().TakeAsync(Colm);
        Assert.Empty(snapshot.Replacements);
        Assert.DoesNotContain(_sql.Commands, sql => sql.Contains("ProductReplacements"));
    }

    private SnapshotStore CreateSnapshotStore()
    {
        var setups = new LocationSetupStore(_db);
        var positions = new LocationPositionStore(_db, _coverage, _clock);
        var chains = new ChainStore(_db, _coverage, _repProducts, _calendar);
        var locations = new RepLocationStore(
            _db, _coverage, positions, new TemporaryClosureStore(_db, _coverage, _clock), _repProducts, chains, _calendar);
        var calls = new CallStore(_db, _coverage, _repProducts, _clock);
        var pricing = new SnapshotPricingStore(_db, _orders, _calendar);
        var leads = new LeadStore(_db, _clock, Options.Create(new LeadOptions()));
        var planner = new PlannerStore(_db, setups, new RepWorkingDayStore(_db, _reps), _calendar);
        var conflicts = new ScheduleConflictStore(_db, new ManagedAreaStore(_db), _clock);
        var locationSnapshots = new SnapshotLocationStore(
            _db,
            locations,
            _repProducts,
            calls,
            new StockSuggestionStore(_db, _coverage, _repProducts),
            setups,
            pricing,
            _orders,
            positions,
            chains,
            _calendar);
        return new SnapshotStore(
            _db,
            _reps,
            new RepHomeStore(_db, _calendar),
            _repProducts,
            pricing,
            locationSnapshots,
            leads,
            new ProspectStore(_db, _clock, leads, _geography, _repProducts),
            _geography,
            planner,
            conflicts,
            new NotSuppliedStore(_db, _repProducts, _calendar, _clock),
            new CycleEndStore(_db, _clock),
            Options.Create(new SyncReminderOptions()),
            _calendar);
    }
}

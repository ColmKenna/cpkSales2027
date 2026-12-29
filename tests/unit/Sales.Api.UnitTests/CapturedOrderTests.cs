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

public sealed class CapturedOrderTests : IAsyncLifetime
{
    private static readonly StaffMember Colm = new("rep-colm", "Colm", null);
    private static readonly DateTimeOffset Morning = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Morning);
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private BusinessCalendar _calendar = null!;
    private GeographyStore _geography = null!;
    private RepStore _reps = null!;
    private CoverageStore _coverage = null!;
    private RepProductStore _repProducts = null!;
    private DraftOrderStore _orders = null!;
    private OrderCutOff _cutOff = null!;
    private CapturedOrderStore _capturedOrders = null!;
    private int _shop;
    private int _otherShop;
    private Guid _paid;
    private Guid _freeDiscontinuing;
    private Guid _runOut;
    private Guid _restricted;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _calendar = new BusinessCalendar(_clock);
        _geography = new GeographyStore(_db);
        _reps = new RepStore(_db);
        _coverage = new CoverageStore(_db, _geography, _reps, _clock);
        _repProducts = new RepProductStore(_db, _clock);
        _cutOff = TestCutOff.At(17, _clock);
        _orders = new DraftOrderStore(_db, _coverage, _repProducts, _cutOff, _clock);
        _capturedOrders = new CapturedOrderStore(_db, _coverage, _repProducts, _orders, _cutOff, _clock);

        int region = (await _geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await _geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await _geography.AddAsync("Arklow", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(customer, "Murphy's", town)).Location!.Id;
        _otherShop = (await customers.AddLocationAsync(customer, "Other Shop", town)).Location!.Id;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, _shop), Colm, "manager", [new ExpectedMove(null, 1)]));
        await new RepAllowanceStore(_db, _reps).SetAsync(Colm, new Allowances(10m, 5));

        var catalog = new CatalogStore(_db, _clock);
        var productStore = new ProductStore(_db, _clock);
        _paid = (await catalog.TryAddAsync("PAID-1", "Paid Balm", 10m)).Item!.Id;
        _freeDiscontinuing = (await catalog.TryAddAsync("DISC-1", "Discontinuing Balm", 10m)).Item!.Id;
        _runOut = (await catalog.TryAddAsync("RUN-1", "Run Out Balm", 10m)).Item!.Id;
        _restricted = (await catalog.TryAddAsync("RES-1", "Restricted Balm", 10m)).Item!.Id;

        await _db.CatalogItems.Where(item => item.Id == _freeDiscontinuing)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.Discontinuing));
        await productStore.SetRunOutAsync(_runOut, 2m, UnitOfMeasure.Each);

        var group = new RestrictionGroup { Name = "Private", NormalizedName = "PRIVATE" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await productStore.SetRestrictionGroupAsync(_restricted, group.Id);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ValidateSnapshotIdempotencyClockClampingAndVisibleReplacements_When_SavingCapturedOrder()
    {
        SnapshotContent snapshot = await CreateSnapshotStore().TakeAsync(Colm);
        DateTimeOffset takenAt = snapshot.TakenAt;
        var callSubmissionId = Guid.NewGuid();
        var call = new Call
        {
            SubmissionId = callSubmissionId,
            SnapshotId = snapshot.Id,
            LocationId = _shop,
            RepId = Colm.Id,
            Channel = CallChannel.InPerson,
            CapturedAtUtc = Morning
        };
        _db.Calls.Add(call);
        await _db.SaveChangesAsync();

        _clock.Advance(TimeSpan.FromHours(1));
        DateTimeOffset now = _clock.GetUtcNow();

        CapturedOrder unknownSnapshot = NewOrder(Guid.NewGuid(), Guid.NewGuid(), takenAt, null,
            [new CapturedLine(_paid, 2m, UnitOfMeasure.Each, 10m)]);
        Assert.Equal(CapturedOrderStatus.NotInSnapshot,
            (await _capturedOrders.SaveAsync(_shop, Colm.Id, unknownSnapshot)).Status);

        CapturedOrder wrongLocation = NewOrder(Guid.NewGuid(), snapshot.Id, takenAt, null,
            [new CapturedLine(_paid, 2m, UnitOfMeasure.Each, 10m)]);
        Assert.Equal(CapturedOrderStatus.NotInSnapshot,
            (await _capturedOrders.SaveAsync(_otherShop, Colm.Id, wrongLocation)).Status);

        CapturedOrder wrongPrice = NewOrder(Guid.NewGuid(), snapshot.Id, takenAt, null,
            [new CapturedLine(_paid, 2m, UnitOfMeasure.Each, 99m)]);
        Assert.Equal(CapturedOrderStatus.DoesNotAddUp,
            (await _capturedOrders.SaveAsync(_shop, Colm.Id, wrongPrice)).Status);

        CapturedOrder tooMuchFree = NewOrder(Guid.NewGuid(), snapshot.Id, takenAt, null,
            [new CapturedLine(_freeDiscontinuing, 6m, UnitOfMeasure.Each, 0m, IsFree: true)]);
        Assert.Equal(CapturedOrderStatus.DoesNotAddUp,
            (await _capturedOrders.SaveAsync(_shop, Colm.Id, tooMuchFree)).Status);

        CapturedOrder freeActive = NewOrder(Guid.NewGuid(), snapshot.Id, takenAt, null,
            [new CapturedLine(_paid, 1m, UnitOfMeasure.Each, 0m, IsFree: true)]);
        Assert.Equal(CapturedOrderStatus.DoesNotAddUp,
            (await _capturedOrders.SaveAsync(_shop, Colm.Id, freeActive)).Status);

        int revisionBefore = await _db.Reps.Where(r => r.Id == Colm.Id).Select(r => r.FreeRevision).SingleAsync();
        var submissionId = Guid.NewGuid();
        CapturedOrder valid = new(
            submissionId,
            new OfflineCapture(snapshot.Id, takenAt.AddHours(-2)),
            callSubmissionId,
            [
                new CapturedLine(_paid, 2m, UnitOfMeasure.Each, 10m),
                new CapturedLine(_freeDiscontinuing, 1m, UnitOfMeasure.Each, 0m, IsFree: true)
            ],
            [],
            [
                new ReplacedProduct(_paid, _freeDiscontinuing),
                new ReplacedProduct(_restricted, _paid)
            ],
            IsFlagged: true,
            FlagNote: "Urgent");

        CapturedOrderResult saved = await _capturedOrders.SaveAsync(_shop, Colm.Id, valid);
        Assert.Equal(CapturedOrderStatus.Saved, saved.Status);

        // Idempotent retry returns the same order; reusing id with another location or snapshot fails.
        Assert.Equal(saved, await _capturedOrders.SaveAsync(_shop, Colm.Id, valid));
        Assert.Equal(CapturedOrderStatus.SavedDifferently,
            (await _capturedOrders.SaveAsync(_otherShop, Colm.Id, valid)).Status);
        Assert.Equal(CapturedOrderStatus.SavedDifferently,
            (await _capturedOrders.SaveAsync(_shop, Colm.Id, valid with
            {
                Captured = new OfflineCapture(Guid.NewGuid(), takenAt)
            })).Status);

        LocationOrder stored = await _db.LocationOrders.AsNoTracking()
            .Include(o => o.Replacements)
            .SingleAsync(o => o.Id == saved.OrderId);
        Assert.Equal(call.Id, stored.CallId);
        DateTimeOffset snapshotTakenAtUtc = await _db.RepSnapshots
            .Where(s => s.Id == snapshot.Id).Select(s => s.TakenAtUtc).SingleAsync();
        Assert.Equal(snapshotTakenAtUtc, stored.CapturedAtUtc);
        Assert.Equal(_paid, Assert.Single(stored.Replacements).ProductId);
        Assert.Equal(revisionBefore + 1,
            await _db.Reps.Where(r => r.Id == Colm.Id).Select(r => r.FreeRevision).SingleAsync());

        // Future client clock clamps down to current server time.
        CapturedOrder future = NewOrder(Guid.NewGuid(), snapshot.Id, takenAt.AddDays(5), null,
            [new CapturedLine(_paid, 1m, UnitOfMeasure.Each, 10m)]);
        CapturedOrderResult futureSaved = await _capturedOrders.SaveAsync(_shop, Colm.Id, future);
        Assert.Equal(now,
            await _db.LocationOrders.Where(o => o.Id == futureSaved.OrderId).Select(o => o.CapturedAtUtc).SingleAsync());
    }

    [Fact]
    public async Task Should_ReportLocationChangesOffSaleAndOversoldProducts_When_ReadingOutcome()
    {
        SnapshotContent snapshot = await CreateSnapshotStore().TakeAsync(Colm);
        CapturedOrder order = NewOrder(
            Guid.NewGuid(),
            snapshot.Id,
            snapshot.TakenAt,
            null,
            [
                new CapturedLine(_paid, 1m, UnitOfMeasure.Each, 10m),
                new CapturedLine(_freeDiscontinuing, 1m, UnitOfMeasure.Each, 0m, IsFree: true),
                new CapturedLine(_runOut, 5m, UnitOfMeasure.Each, 10m)
            ]);

        CapturedOrderResult saved = await _capturedOrders.SaveAsync(_shop, Colm.Id, order);
        Assert.Equal(CapturedOrderStatus.Saved, saved.Status);
        int orderId = saved.OrderId!.Value;

        // Reassign location, permanently close it, push free allowance past limit, and retire paid product.
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Location, _shop), new StaffMember("rep-other", "Other", null), "manager",
            [new ExpectedMove(Colm.Id, 1)]));
        _db.PermanentClosures.Add(new PermanentClosure
        {
            LocationId = _shop, ClosedById = "ho-1", ClosedAtUtc = _clock.GetUtcNow()
        });
        await _db.SaveChangesAsync();
        await new RepAllowanceStore(_db, _reps).SetAsync(Colm, new Allowances(10m, 0));
        await new ProductRetirementStore(_db, _clock).RetireAsync(_paid);

        CapturedOrderOutcome pendingOutcome = await _capturedOrders.ReadOutcomeAsync(orderId, Colm.Id);
        Assert.NotNull(pendingOutcome.CutOffAt);
        Assert.Contains(CaptureChange.LocationReassigned, pendingOutcome.Changes);
        Assert.Contains(CaptureChange.LocationClosed, pendingOutcome.Changes);
        Assert.Contains(CaptureChange.OverFreeAllowance, pendingOutcome.Changes);
        Assert.Equal([_paid], pendingOutcome.OffSaleIds);
        Assert.Equal([_runOut], pendingOutcome.OversoldIds);

        await _db.LocationOrders.Where(o => o.Id == orderId)
            .ExecuteUpdateAsync(o => o.SetProperty(row => row.State, LocationOrderState.Accepted));
        CapturedOrderOutcome acceptedOutcome = await _capturedOrders.ReadOutcomeAsync(orderId, Colm.Id);
        Assert.Null(acceptedOutcome.CutOffAt);
        Assert.Empty(acceptedOutcome.OffSaleIds);
        Assert.Empty(acceptedOutcome.OversoldIds);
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
            _geography,
            planner,
            conflicts,
            Options.Create(new SyncReminderOptions()),
            _calendar);
    }

    private static CapturedOrder NewOrder(
        Guid submissionId,
        Guid snapshotId,
        DateTimeOffset capturedAt,
        Guid? callSubmissionId,
        IReadOnlyList<CapturedLine> lines) =>
        new(submissionId, new OfflineCapture(snapshotId, capturedAt), callSubmissionId, lines, [], [], false, null);
}

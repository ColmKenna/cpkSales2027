using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class CapturedOrderTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly SqlCaptureInterceptor _sql = new();
    private SnapshotReader _reader = null!;
    private int _unpacks;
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
        _db = _database.CreateContext(_sql);
        _calendar = new BusinessCalendar(_clock);
        _geography = new GeographyStore(_db);
        _reps = new RepStore(_db);
        _coverage = new CoverageStore(_db, _geography, _reps, _clock);
        _repProducts = new RepProductStore(_db, _clock);
        _cutOff = TestCutOff.At(17, _clock);
        _orders = new DraftOrderStore(_db, _coverage, _repProducts, _cutOff, _clock);
        _reader = new SnapshotReader(128L * 1024 * 1024, bytes =>
        {
            _unpacks++;
            return SnapshotFacts.Unpack(bytes);
        });
        _capturedOrders = new CapturedOrderStore(_db, _coverage, _repProducts, _orders, _cutOff, _clock, _reader);

        int town = await _geography.AddTownAsync("Arklow");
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
        _reader.Dispose();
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

    [Theory]
    [InlineData(2026, 7, 15, 2026, 7, 1, 0)]
    [InlineData(2026, 6, 30, 2026, 7, 1, 0)]
    [InlineData(2025, 12, 31, 2026, 1, 15, 0)]
    [InlineData(2026, 8, 1, 2026, 7, 31, 5)]
    [InlineData(2027, 1, 1, 2026, 12, 31, 5)]
    public void Should_ResetFreeAllowanceOnlyInLaterMonth_When_EvaluatingSnapshotPricesFreeOn(
        int dayYear, int dayMonth, int dayDay, int takenYear, int takenMonth, int takenDay, int expected)
    {
        var day = new DateOnly(dayYear, dayMonth, dayDay);
        var takenAt = new DateTimeOffset(takenYear, takenMonth, takenDay, 10, 0, 0, TimeSpan.Zero);

        Assert.Equal((decimal)expected, SnapshotPrices.FreeOn(day, takenAt, remaining: 0m, perMonth: 5));
    }

    [Fact]
    public async Task Should_ClampPastMonthTimestampForFreeAllowanceAndGivenOn_When_SavingCapturedOrder()
    {
        SnapshotContent initial = await CreateSnapshotStore().TakeAsync(Colm);
        CapturedOrder backdated = NewOrder(
            Guid.NewGuid(),
            initial.Id,
            initial.TakenAt.AddMonths(-1),
            null,
            [new CapturedLine(_freeDiscontinuing, 5m, UnitOfMeasure.Each, 0m, IsFree: true)]);

        CapturedOrderResult saved = await _capturedOrders.SaveAsync(_shop, Colm.Id, backdated);
        Assert.Equal(CapturedOrderStatus.Saved, saved.Status);

        DateOnly? givenOn = await _db.LocationOrderLines
            .Where(line => line.OrderId == saved.OrderId && line.IsFree)
            .Select(line => line.GivenOn)
            .SingleAsync();
        Assert.Equal<DateOnly?>(new DateOnly(2026, 7, 1), givenOn);

        SnapshotContent exhausted = await CreateSnapshotStore().TakeAsync(Colm);
        Assert.Equal(0m, exhausted.Pricing.FreeRemaining);

        CapturedOrder bypass = NewOrder(
            Guid.NewGuid(),
            exhausted.Id,
            exhausted.TakenAt.AddMonths(-1),
            null,
            [new CapturedLine(_freeDiscontinuing, 1m, UnitOfMeasure.Each, 0m, IsFree: true)]);
        Assert.Equal(CapturedOrderStatus.DoesNotAddUp,
            (await _capturedOrders.SaveAsync(_shop, Colm.Id, bypass)).Status);
    }

    [Fact]
    public async Task Should_RejectFuturePromotionBeforeMidnight_And_AllowLegitimatePostMidnightOrder()
    {
        int customer = await _db.Locations.Where(l => l.Id == _shop).Select(l => l.CustomerId).SingleAsync();
        var promotion = new SpendThresholdPromotion
        {
            Name = "Starts tomorrow",
            NormalizedName = "STARTS TOMORROW",
            StartsOn = new DateOnly(2026, 7, 2),
            MinimumSpend = 50m,
            OrderDiscount = 5m,
            CreatedAtUtc = Morning,
            Customers = { new PromotionCustomer { CustomerId = customer } }
        };
        _db.Promotions.Add(promotion);
        await _db.SaveChangesAsync();

        // 22:00 UTC is 23:00 Ireland time on 2026-07-01.
        _clock.SetUtcNow(new DateTimeOffset(2026, 7, 1, 22, 0, 0, TimeSpan.Zero));
        SnapshotContent snapshot = await CreateSnapshotStore().TakeAsync(Colm);

        // Before midnight (23:30 Ireland time), a future timestamp cannot claim tomorrow's promotion.
        _clock.SetUtcNow(new DateTimeOffset(2026, 7, 1, 22, 30, 0, TimeSpan.Zero));
        CapturedOrder early = new(
            Guid.NewGuid(),
            new OfflineCapture(snapshot.Id, new DateTimeOffset(2026, 7, 2, 1, 0, 0, TimeSpan.Zero)),
            null,
            [new CapturedLine(_paid, 6m, UnitOfMeasure.Each, 10m)],
            [new ReviewedOffer(promotion.Id, 1m, 5m)],
            [],
            IsFlagged: false,
            FlagNote: null);
        Assert.Equal(CapturedOrderStatus.DoesNotAddUp,
            (await _capturedOrders.SaveAsync(_shop, Colm.Id, early)).Status);

        // After midnight (02:00 Ireland time on 2026-07-02), a legitimate post-midnight order succeeds.
        _clock.SetUtcNow(new DateTimeOffset(2026, 7, 2, 1, 0, 0, TimeSpan.Zero));
        CapturedOrder afterMidnight = early with
        {
            SubmissionId = Guid.NewGuid(),
            Captured = new OfflineCapture(snapshot.Id, new DateTimeOffset(2026, 7, 2, 0, 30, 0, TimeSpan.Zero))
        };
        Assert.Equal(CapturedOrderStatus.Saved,
            (await _capturedOrders.SaveAsync(_shop, Colm.Id, afterMidnight)).Status);
    }

    [Fact]
    public async Task Should_PriceAnOrderAtAProspect_When_TheSnapshotHasNoLocationForItOrHasOneWithATier()
    {
        var leads = new LeadStore(_db, _clock, Options.Create(new LeadOptions()));
        var sent = Guid.NewGuid();
        int town = await _db.Towns.Select(row => row.Id).SingleAsync();
        await new ProspectStore(_db, _clock, leads, _geography, _repProducts).CreateAsync(
            Colm.Id, new ProspectEntry(sent, null, "Harbour Vet", town, Susceptibility.High, null, null));
        var promotion = new SpendThresholdPromotion
        {
            Name = "For everyone", NormalizedName = "FOR EVERYONE", StartsOn = new DateOnly(2026, 7, 1), MinimumSpend = 50m,
            OrderDiscount = 5m, CreatedAtUtc = Morning
        };
        _db.Promotions.Add(promotion);
        await _db.SaveChangesAsync();
        SnapshotContent before = await CreateSnapshotStore().TakeAsync(Colm);
        Assert.False(Assert.Single(before.Prospects).HasLocation);
        int location = (await new ProspectLocationStore(_db, _coverage, _reps).FindPlaceAsync(Colm, sent))!.LocationId;
        CapturedOrder order = NewOrder(
            Guid.NewGuid(), before.Id, before.TakenAt, null, [new CapturedLine(_paid, 6m, UnitOfMeasure.Each, 10m)]) with
        {
            Offers = [new ReviewedOffer(promotion.Id, 1m, 5m)], ProspectId = sent
        };

        // Without the prospect, the order is for a location that the tablet did not have.
        Assert.Equal(CapturedOrderStatus.NotInSnapshot,
            (await _capturedOrders.SaveAsync(location, Colm.Id, order with { ProspectId = null })).Status);
        CapturedOrderResult saved = await _capturedOrders.SaveAsync(location, Colm.Id, order);
        Assert.Equal(CapturedOrderStatus.Saved, saved.Status);
        Assert.Equal(saved, await _capturedOrders.SaveAsync(location, Colm.Id, order));

        // Once the prospect has a location in the snapshot, its customer's tier counts, however the order is sent.
        var tier = new PriceTier { Name = "Trade", NormalizedName = "TRADE", PercentOff = 20m };
        _db.PriceTiers.Add(tier);
        await _db.SaveChangesAsync();
        int customer = await _db.Locations.Where(row => row.Id == location).Select(row => row.CustomerId).SingleAsync();
        _db.CustomerPriceTiers.Add(new CustomerPriceTier { CustomerId = customer, TierId = tier.Id });
        await _db.SaveChangesAsync();
        SnapshotContent after = await CreateSnapshotStore().TakeAsync(Colm);
        Assert.True(Assert.Single(after.Prospects).HasLocation);
        Assert.Equal(sent, Assert.Single(after.Locations, row => row.Match.Id == location).ProspectId);
        Assert.Null(Assert.Single(after.Locations, row => row.Match.Id == _shop).ProspectId);
        CapturedOrder cheaper = NewOrder(
            Guid.NewGuid(), after.Id, after.TakenAt, null, [new CapturedLine(_paid, 2m, UnitOfMeasure.Each, 8m)]);
        Assert.Equal(CapturedOrderStatus.Saved,
            (await _capturedOrders.SaveAsync(location, Colm.Id, cheaper with { ProspectId = sent })).Status);
        Assert.Equal(CapturedOrderStatus.Saved,
            (await _capturedOrders.SaveAsync(location, Colm.Id, cheaper with { SubmissionId = Guid.NewGuid() })).Status);
    }

    [Fact]
    public async Task Should_ValidateOrdersAndRangeReviewsFromOneSnapshot()
    {
        SnapshotContent content = await CreateSnapshotStore().TakeAsync(Colm);
        CountableProduct sample = content.Products.Single(product => product.Id == _paid);
        CountableProduct[] extra = [.. Enumerable.Range(0, 1000).Select(_ => sample with { Id = Guid.NewGuid() })];
        var id = Guid.NewGuid();
        _db.RepSnapshots.Add(new RepSnapshot
        {
            Id = id, RepId = Colm.Id, TakenAtUtc = Morning, LocationIds = [_shop],
            Prices = SnapshotFacts.Of(content with { Products = [.. content.Products, .. extra] }).Pack()
        });
        await _db.SaveChangesAsync();
        var calls = new CallStore(_db, _coverage, _repProducts, _clock, _reader);
        var order = NewOrder(Guid.NewGuid(), id, Morning, null, [new CapturedLine(_paid, 2, UnitOfMeasure.Each, 10)]);
        var proposal = new CallSubmission(Guid.NewGuid(), CallChannel.InPerson, null, [], [])
        {
            Captured = order.Captured, RangeChanges = [new RangeChange(999, RangeChangeKind.Assign)]
        };
        await MeasureAsync("order", 1, async () =>
        {
            CapturedOrderResult result = await _capturedOrders.SaveAsync(_shop, Colm.Id,
                order with { SubmissionId = Guid.NewGuid() });
            Assert.Equal(CapturedOrderStatus.Saved, result.Status);
            CapturedOrderOutcome outcome = await _capturedOrders.ReadOutcomeAsync(result.OrderId!.Value, Colm.Id);
            Assert.Equal(result.OrderId, outcome.Id);
            Assert.Empty(outcome.Changes);
            Assert.Empty(outcome.OffSaleIds);
            Assert.Empty(outcome.OversoldIds);
        });
        await MeasureAsync("disallowed range proposal", 0, async () =>
        {
            SaveCallResult result = await calls.SaveAsync(_shop, Colm.Id, proposal with { SubmissionId = Guid.NewGuid() });
            Assert.Equal(SaveCallStatus.RangesChanged, result.Status);
        });

        Assert.Equal(1, _unpacks);

        async Task MeasureAsync(string label, int expectedReads, Func<Task> upload)
        {
            _sql.Commands.Clear();
            await upload();
            // SQLite completes synchronously. Report timings and allocations without machine-dependent thresholds.
            double[] times = new double[20];
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < times.Length; i++)
            {
                long start = Stopwatch.GetTimestamp();
                await upload();
                times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            long bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / times.Length;
            int reads = _sql.Commands.Count(sql => sql.Contains("RepSnapshots"));
            Assert.Equal(expectedReads, reads);
            output.WriteLine($"{label}: {reads} snapshot queries including warmup, {bytes} bytes/upload, p95 {times.Order().ElementAt(18):F3} ms");
        }
    }

    [Fact]
    public async Task Should_ReadOnceForAColdProposalAndRespectLegacySnapshots()
    {
        var calls = new CallStore(_db, _coverage, _repProducts, _clock, _reader);
        SnapshotContent content = await CreateSnapshotStore().TakeAsync(Colm);
        var proposal = new CallSubmission(Guid.NewGuid(), CallChannel.InPerson, "Review", [], [])
        {
            Captured = new OfflineCapture(content.Id, Morning), RangeChanges = [new RangeChange(999, RangeChangeKind.Assign)]
        };
        _sql.Commands.Clear();
        Assert.Equal(SaveCallStatus.RangesChanged, (await calls.SaveAsync(_shop, Colm.Id, proposal)).Status);
        Assert.Equal(SaveCallStatus.NotInSnapshot, (await calls.SaveAsync(_otherShop, Colm.Id, proposal)).Status);
        Assert.Equal(SaveCallStatus.NotInSnapshot, (await calls.SaveAsync(_shop, "other", proposal)).Status);
        Assert.Single(_sql.Commands, sql => sql.Contains("RepSnapshots"));
        Assert.Equal(1, _unpacks);

        var legacy = new OfflineCapture(Guid.NewGuid(), Morning);
        _db.RepSnapshots.Add(new RepSnapshot
        {
            Id = legacy.SnapshotId, RepId = Colm.Id, TakenAtUtc = Morning, LocationIds = [_shop]
        });
        await _db.SaveChangesAsync();
        var call = proposal with { Captured = legacy };
        Assert.Equal(SaveCallStatus.RangesChanged, (await calls.SaveAsync(_shop, Colm.Id, call)).Status);
        Assert.Equal(SaveCallStatus.Saved, (await calls.SaveAsync(_shop, Colm.Id, call with { RangeChanges = [] })).Status);
        CapturedOrder order = NewOrder(Guid.NewGuid(), legacy.SnapshotId, Morning, null, []);
        Assert.Equal(CapturedOrderStatus.NotInSnapshot, (await _capturedOrders.SaveAsync(_shop, Colm.Id, order)).Status);
        Assert.Equal(1, _unpacks);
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

    private static CapturedOrder NewOrder(
        Guid submissionId,
        Guid snapshotId,
        DateTimeOffset capturedAt,
        Guid? callSubmissionId,
        IReadOnlyList<CapturedLine> lines) =>
        new(submissionId, new OfflineCapture(snapshotId, capturedAt), callSubmissionId, lines, [], [], false, null);
}

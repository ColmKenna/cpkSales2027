using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Targets;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class RepPerformanceStoreTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Fiona = "manager-fiona";
    private static readonly StaffMember Colm = new("rep-colm", "Colm", "colm@example.com");
    private static readonly StaffMember Aoife = new("rep-aoife", "Aoife", "aoife@example.com");

    // 26 Nov 2026 -> 36 days inclusive left in Q4 2026 -> "5 weeks left".
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 26, 10, 0, 0, TimeSpan.Zero));
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private OrderAcceptanceStore _acceptance = null!;
    private RepPerformanceStore _store = null!;
    private Guid _sunProduct, _generalProduct, _restrictedProduct;
    private int _summerRange, _restrictedRange;
    private int _shopLow, _shopMid, _shopHigh, _shopUntargeted, _aoifeBranch;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        var reps = new RepStore(_db);
        await reps.SaveAsync(Colm);
        await reps.SaveAsync(Aoife);
        _coverage = new CoverageStore(_db, geography, reps, _clock);
        var calendar = new BusinessCalendar(_clock);
        _acceptance = new OrderAcceptanceStore(_db, TestCutOff.At(17, _clock), _clock);
        _store = new RepPerformanceStore(_db, new RepProductStore(_db, _clock), calendar);

        var group = new RestrictionGroup { Name = "Rx Only", NormalizedName = "RX ONLY" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();

        var sun = new CatalogItem
        {
            Id = Guid.NewGuid(), Sku = "SUN-01", Name = "SPF30", UnitPrice = 100m, Unit = UnitOfMeasure.Each
        };
        var general = new CatalogItem
        {
            Id = Guid.NewGuid(), Sku = "GEN-01", Name = "Cream", UnitPrice = 100m, Unit = UnitOfMeasure.Each
        };
        var restricted = new CatalogItem
        {
            Id = Guid.NewGuid(), Sku = "RX-01", Name = "Rx Med", UnitPrice = 50m, Unit = UnitOfMeasure.Each,
            RestrictionGroupId = group.Id
        };
        _db.CatalogItems.AddRange(sun, general, restricted);
        await _db.SaveChangesAsync();
        _sunProduct = sun.Id;
        _generalProduct = general.Id;
        _restrictedProduct = restricted.Id;

        var summer = new ProductRange
        {
            Name = "Summer 2027", NormalizedName = "SUMMER 2027",
            Products = [new RangeProduct { ProductId = _sunProduct }]
        };
        var rxRange = new ProductRange
        {
            Name = "Restricted Range", NormalizedName = "RESTRICTED RANGE",
            Products = [new RangeProduct { ProductId = _restrictedProduct }]
        };
        _db.ProductRanges.AddRange(summer, rxRange);
        await _db.SaveChangesAsync();
        _summerRange = summer.Id;
        _restrictedRange = rxRange.Id;

        int leinster = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int wicklow = (await geography.AddAsync("Wicklow", leinster, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", leinster, wicklow)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shopLow = (await customers.AddLocationAsync(customer, "Low Shop", town)).Location!.Id;
        _shopMid = (await customers.AddLocationAsync(customer, "Mid Shop", town)).Location!.Id;
        _shopHigh = (await customers.AddLocationAsync(customer, "High Shop", town)).Location!.Id;
        _shopUntargeted = (await customers.AddLocationAsync(customer, "Untargeted Shop", town)).Location!.Id;
        _aoifeBranch = (await customers.AddLocationAsync(customer, "Aoife Branch", town)).Location!.Id;

        foreach (int loc in new[] { _shopLow, _shopMid, _shopHigh, _shopUntargeted })
            await _coverage.AssignAsync(new PlaceKey(CoverageLevel.Location, loc), Colm, Fiona, [new ExpectedMove(null, 1)]);
        await _coverage.AssignAsync(new PlaceKey(CoverageLevel.Location, _aoifeBranch), Aoife, Fiona, [new ExpectedMove(null, 1)]);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_StampAttributedRepAtAcceptance_AndNeverMoveRetrospectively()
    {
        DateTimeOffset submittedBeforeCutOff = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);
        int dueOrderId = await AddOrderAsync(_shopLow, capturedBy: Colm.Id, LocationOrderState.Pending,
            submittedBeforeCutOff, (_sunProduct, 10m, 100m, false));
        int heldOrderId = await AddOrderAsync(_shopMid, capturedBy: Colm.Id, LocationOrderState.Held,
            submittedBeforeCutOff, (_generalProduct, 5m, 100m, false));
        int multiBranchOrderId = await AddOrderAsync(_aoifeBranch, capturedBy: Colm.Id, LocationOrderState.Pending,
            submittedBeforeCutOff, (_sunProduct, 20m, 100m, false));

        Assert.Equal(2, await _acceptance.AcceptDueAsync());
        Assert.Equal(ReleaseOrderStatus.Accepted, await _acceptance.AcceptHeldAsync(heldOrderId, revision: 1));

        // Stamp matches Primary Rep of For Location (not Capturing Rep).
        Assert.Equal(Colm.Id, (await _db.LocationOrders.SingleAsync(o => o.Id == dueOrderId)).AttributedRepId);
        Assert.Equal(Colm.Id, (await _db.LocationOrders.SingleAsync(o => o.Id == heldOrderId)).AttributedRepId);
        Assert.Equal(Aoife.Id, (await _db.LocationOrders.SingleAsync(o => o.Id == multiBranchOrderId)).AttributedRepId);

        // Move Low Shop from Colm to Aoife AFTER acceptance: attribution must NOT move!
        await _coverage.AssignAsync(new PlaceKey(CoverageLevel.Location, _shopLow), Aoife, Fiona, [new ExpectedMove(Colm.Id, 1)]);
        Assert.Equal(Colm.Id, (await _db.LocationOrders.AsNoTracking().SingleAsync(o => o.Id == dueOrderId)).AttributedRepId);

        RepPerformanceView colm = await _store.ReadAsync(Colm.Id, new TargetPeriod(TargetPeriodKind.Quarter, 2026, 4));
        Assert.Equal(1500m, colm.ActualValue);
        Assert.Contains(colm.Locations, l => l.LocationId == _shopLow && !l.CanOpen && l.ActualValue == 1000m);
        Assert.DoesNotContain(colm.Locations, l => l.LocationId == _aoifeBranch);

        RepPerformanceView aoife = await _store.ReadAsync(Aoife.Id, new TargetPeriod(TargetPeriodKind.Quarter, 2026, 4));
        Assert.Equal(2000m, aoife.ActualValue);
    }

    [Fact]
    public async Task Should_ComputeGrossBeforeSpendThreshold_UnfulfilledNote_Ranges_AndSorting()
    {
        DateTimeOffset now = _clock.GetUtcNow();
        _db.RepTargets.Add(new RepTarget
        {
            RepId = Colm.Id, PeriodKind = TargetPeriodKind.Quarter, Year = 2026, PeriodNumber = 4,
            ValueTarget = 40000m, UpdatedAtUtc = now, UpdatedById = Fiona
        });
        _db.RepRangeTargets.AddRange(
            new RepRangeTarget
            {
                RepId = Colm.Id, RangeId = _summerRange, PeriodKind = TargetPeriodKind.Quarter, Year = 2026, PeriodNumber = 4,
                ValueTarget = 20000m, UpdatedAtUtc = now, UpdatedById = Fiona
            },
            new RepRangeTarget
            {
                RepId = Colm.Id, RangeId = _restrictedRange, PeriodKind = TargetPeriodKind.Quarter, Year = 2026, PeriodNumber = 4,
                ValueTarget = 1000m, UpdatedAtUtc = now, UpdatedById = Fiona
            });
        _db.LocationTargets.AddRange(
            new LocationTarget
            {
                LocationId = _shopLow, PeriodKind = TargetPeriodKind.Quarter, Year = 2026, PeriodNumber = 4,
                ValueTarget = 10000m, UpdatedAtUtc = now, UpdatedById = Fiona
            },
            new LocationTarget
            {
                LocationId = _shopMid, PeriodKind = TargetPeriodKind.Quarter, Year = 2026, PeriodNumber = 4,
                ValueTarget = 20000m, UpdatedAtUtc = now, UpdatedById = Fiona
            },
            new LocationTarget
            {
                LocationId = _shopHigh, PeriodKind = TargetPeriodKind.Quarter, Year = 2026, PeriodNumber = 4,
                ValueTarget = 10000m, UpdatedAtUtc = now, UpdatedById = Fiona
            });

        // Spend threshold promotion attached to order — actuals must stay GROSS (€10,000, not €9,500).
        var spendPromo = new SpendThresholdPromotion
        {
            Name = "€500 off", NormalizedName = "€500 OFF", StartsOn = new DateOnly(2026, 10, 1),
            MinimumSpend = 5000m, OrderDiscount = 500m, CreatedAtUtc = now
        };
        _db.Promotions.Add(spendPromo);
        await _db.SaveChangesAsync();

        // Accepted orders totalling €26,400 gross: Low (€2,000 = 20%), Mid (€15,400 = 77%), High (€9,000 = 90%).
        // €1,240 is on a partially despatched order (must show in Unfulfilled Note without reducing actuals).
        int o1 = await AddOrderAsync(_shopLow, Colm.Id, LocationOrderState.Accepted, now,
            (_sunProduct, 20m, 100m, false), attributedTo: Colm.Id, despatched: DespatchProgress.All);
        int o2 = await AddOrderAsync(_shopMid, Colm.Id, LocationOrderState.Accepted, now,
            (_sunProduct, 100m, 100m, false), attributedTo: Colm.Id, despatched: DespatchProgress.All);
        _db.LocationOrderOffers.Add(new LocationOrderOffer
        {
            OrderId = o2, PromotionId = spendPromo.Id, Quantity = 1m, Discount = 500m
        });
        await AddOrderAsync(_shopMid, Colm.Id, LocationOrderState.Accepted, now,
            (_generalProduct, 54m, 100m, false), attributedTo: Colm.Id, despatched: DespatchProgress.All);
        await AddOrderAsync(_shopHigh, Colm.Id, LocationOrderState.Accepted, now,
            (_generalProduct, 77.6m, 100m, false), attributedTo: Colm.Id, despatched: DespatchProgress.All);
        await AddOrderAsync(_shopHigh, Colm.Id, LocationOrderState.Accepted, now,
            (_generalProduct, 12.4m, 100m, false), attributedTo: Colm.Id, despatched: DespatchProgress.Part);

        // Non-accepted orders must NEVER count.
        await AddOrderAsync(_shopUntargeted, Colm.Id, LocationOrderState.Draft, now, (_sunProduct, 50m, 100m, false), attributedTo: Colm.Id);
        await AddOrderAsync(_shopUntargeted, Colm.Id, LocationOrderState.Pending, now, (_sunProduct, 50m, 100m, false), attributedTo: Colm.Id);
        await AddOrderAsync(_shopUntargeted, Colm.Id, LocationOrderState.Held, now, (_sunProduct, 50m, 100m, false), attributedTo: Colm.Id);
        await AddOrderAsync(_shopUntargeted, Colm.Id, LocationOrderState.Rejected, now, (_sunProduct, 50m, 100m, false), attributedTo: Colm.Id);
        await AddOrderAsync(_shopUntargeted, Colm.Id, LocationOrderState.Cancelled, now, (_sunProduct, 50m, 100m, false), attributedTo: Colm.Id);
        await _db.SaveChangesAsync();

        RepPerformanceView view = await _store.ReadAsync(Colm.Id, new TargetPeriod(TargetPeriodKind.Quarter, 2026, 4));
        Assert.Equal(26400m, view.ActualValue);
        Assert.Equal(40000m, view.ValueTarget);
        Assert.Equal(66m, view.ValuePercent);
        Assert.Equal("5 weeks left", view.TimeLeftText);
        Assert.Equal(1240m, view.UnfulfilledValue);
        Assert.Equal(1, view.UnfulfilledOrderCount);

        // Restricted-only Range is completely hidden from Colm.
        RepRangePerformanceRow range = Assert.Single(view.Ranges);
        Assert.Equal("Summer 2027", range.RangeName);
        Assert.Equal(12000m, range.ActualValue);
        Assert.Equal(60m, range.ValuePercent);

        // Sorted lowest % attainment first, untargeted last.
        Assert.Equal(
            [_shopLow, _shopMid, _shopHigh, _shopUntargeted],
            view.Locations.Select(l => l.LocationId));
        Assert.Equal(0m, view.Locations[^1].ActualValue);
    }

    [Fact]
    public async Task TeamPaceUsesCalendarDaysAndFrozenAttribution()
    {
        var calendar = new BusinessCalendar(_clock);
        var targets = new RepTargetStore(_db, new TargetRepFilter(_db, new ManagedAreaStore(_db)),
            new RepStore(_db), calendar, _clock);
        var sheet = await targets.ReadSheetAsync(Fiona, [Aoife, Colm], null, true);
        var now = _clock.GetUtcNow();
        await AddOrderAsync(_aoifeBranch, Colm.Id, LocationOrderState.Accepted, now,
            (_sunProduct, 3m, 100m, false), attributedTo: Aoife.Id);
        await AddOrderAsync(_shopLow, Colm.Id, LocationOrderState.Held, now,
            (_sunProduct, 2m, 100m, false), attributedTo: Colm.Id);
        await AddOrderAsync(_shopLow, Colm.Id, LocationOrderState.Accepted, now.AddMonths(-3),
            (_sunProduct, 2m, 100m, false), attributedTo: Colm.Id);

        var team = await new TeamPerformanceStore(_db, calendar).ReadAsync(sheet);
        Assert.Equal(57m / 92, team.Pace);
        Assert.Equal(new TeamActual(Aoife.Id, 300m, 3m), Assert.Single(team.Actuals));
    }

    [Fact]
    public async Task CapturesIncludeSpecialistSalesWithoutMovingBranchCredit()
    {
        var calendar = new BusinessCalendar(_clock);
        var targets = new RepTargetStore(_db, new TargetRepFilter(_db, new ManagedAreaStore(_db)),
            new RepStore(_db), calendar, _clock);
        var sheet = await targets.ReadSheetAsync(Fiona, [Aoife, Colm], null, true);
        var now = _clock.GetUtcNow();
        var customer = await _db.Locations.Where(l => l.Id == _aoifeBranch).Select(l => l.CustomerId).SingleAsync();
        _db.SpecialistAssignments.Add(new SpecialistAssignment
        {
            RepId = Colm.Id, AssignedById = Fiona, AssignedAtUtc = now.AddDays(-1),
            Groups = [new SpecialistScopeGroup { CustomerId = customer }]
        });
        await _db.SaveChangesAsync();
        await AddOrderAsync(_aoifeBranch, Colm.Id, LocationOrderState.Accepted, now,
            (_sunProduct, 3m, 100m, false), attributedTo: Aoife.Id);
        var store = new TeamPerformanceStore(_db, calendar);
        Assert.Empty((await store.ReadAsync(sheet)).Captures);
        var team = await store.ReadAsync(sheet, captured: true);
        Assert.Equal(Aoife.Id, Assert.Single(team.Actuals).RepId);
        var order = Assert.Single(team.Captures);
        Assert.Equal((Colm.Id, "Specialist", 300m, 3m), (order.RepId, order.Role, order.Value, order.Units));
    }

    [Fact]
    public async Task Should_ReadFiftyOrdersAcrossMonthsWithRoundedPriorYearTotals()
    {
        var first = new DateOnly(2026, 8, 1);
        List<int> ids = [];
        for (int i = 0; i < 50; i++)
        {
            DateOnly month = first.AddMonths(i % 10);
            ids.Add(await AddOrderAsync(_shopHigh, Colm.Id, LocationOrderState.Pending,
                BusinessCalendar.StartOf(month), (_generalProduct, 3, 10, false)));
        }
        for (int i = 0; i < 10; i++)
        {
            DateOnly prior = first.AddMonths(i).AddYears(-1);
            for (int j = 0; j < 10; j++)
                await AddOrderAsync(_shopHigh, Colm.Id, LocationOrderState.Accepted,
                    BusinessCalendar.StartOf(prior).AddMinutes(j), (_generalProduct, 1.005m + i, 1, false));
            await AddOrderAsync(_shopHigh, Colm.Id, LocationOrderState.Accepted,
                BusinessCalendar.StartOf(prior.AddMonths(1)).AddSeconds(-1), (_generalProduct, 0.004m, 1, false));
        }

        var counter = new CommandCounter();
        var sql = new SqlCaptureInterceptor();
        await using OrderingDbContext db = _database.CreateContext(counter, sql);
        var store = new LargeBaselineStore(db);
        int[] page = [.. ids];
        await store.ReadAsync(page);
        int before = counter.Count;
        sql.Commands.Clear();
        var watch = Stopwatch.StartNew();
        Dictionary<int, LargeBaseline> results = await store.ReadAsync(page);
        watch.Stop();
        output.WriteLine($"50 orders, 10 months, 110 historical lines: {counter.Count - before} commands in {watch.Elapsed.TotalMilliseconds:F2} ms");
        Assert.InRange(counter.Count - before, 1, 5);
        string history = Assert.Single(sql.Commands, command => command.Contains("LocationOrderLines") &&
            command.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("sum(", history, StringComparison.OrdinalIgnoreCase);
        for (int i = 0; i < ids.Count; i++)
        {
            int offset = i % 10;
            Assert.Equal(new LargeBaseline(first.AddMonths(offset), 10 * (1.01m + offset), 30, BaselineSource.PriorYear),
                results[ids[i]]);
        }
    }

    [Fact]
    public async Task Should_KeepOneHistoryQuery_When_EveryOrderHasADifferentMonth()
    {
        List<int> ids = [];
        var first = new DateOnly(2022, 1, 1);
        for (int i = 0; i < 50; i++)
            ids.Add(await AddOrderAsync(_shopLow, Colm.Id, LocationOrderState.Pending,
                BusinessCalendar.StartOf(first.AddMonths(i)), (_generalProduct, 1, 10, false)));
        await AddOrderAsync(_shopLow, Colm.Id, LocationOrderState.Accepted,
            BusinessCalendar.StartOf(first.AddMonths(49).AddYears(-1)), (_generalProduct, 1.005m, 1, false));
        var counter = new CommandCounter();
        await using OrderingDbContext db = _database.CreateContext(counter);
        var result = await new LargeBaselineStore(db).ReadAsync([.. ids]);
        Assert.Equal(ids[^1], Assert.Single(result).Key);
        Assert.Equal(1.01m, result[ids[^1]].Expected);
        Assert.InRange(counter.Count, 1, 5);
    }

    [Fact]
    public async Task Should_SeparateYearsAndSkipPresentOwners_When_AttributionIsFrozen()
    {
        DateTimeOffset at = BusinessCalendar.StartOf(new DateOnly(2026, 10, 1));
        _db.LocationTargets.Add(new LocationTarget
        {
            LocationId = _shopLow, Year = 2026, PeriodNumber = 10, PeriodKind = TargetPeriodKind.Month,
            ValueTarget = 100, UpdatedById = Fiona, UpdatedAtUtc = at
        });
        _db.RepRangeTargets.Add(new RepRangeTarget
        {
            RepId = Colm.Id, RangeId = _summerRange, Year = 2027, PeriodNumber = 4,
            PeriodKind = TargetPeriodKind.Quarter, ValueTarget = 900, UpdatedById = Fiona, UpdatedAtUtc = at
        });
        await _db.SaveChangesAsync();
        int direct = await AddOrderAsync(_shopLow, Colm.Id, LocationOrderState.Pending, at, (_sunProduct, 1, 25, false));
        int frozen = await AddOrderAsync(_shopLow, Aoife.Id, LocationOrderState.Accepted, at.AddYears(1),
            (_sunProduct, 1, 25, false), attributedTo: Colm.Id);
        int nobody = await AddOrderAsync(_shopMid, Colm.Id, LocationOrderState.Accepted, at.AddYears(1),
            (_sunProduct, 1, 25, false));
        var sql = new SqlCaptureInterceptor();
        await using OrderingDbContext db = _database.CreateContext(sql);
        var results = await new LargeBaselineStore(db).ReadAsync([direct, frozen, nobody]);
        Assert.Equal((BaselineSource.Location, 100m), (results[direct].Source, results[direct].Expected));
        Assert.Equal((BaselineSource.Range, 300m), (results[frozen].Source, results[frozen].Expected));
        Assert.DoesNotContain(nobody, results.Keys);
        Assert.DoesNotContain(sql.Commands, command => command.Contains("TerritoryAssignments"));
    }

    [Fact]
    public async Task BaselinesPreferLocationThenOwnerRangeThenSameLocationLastYear()
    {
        var at = new DateTimeOffset(2026, 9, 30, 23, 30, 0, TimeSpan.Zero);
        _db.LocationTargets.Add(new LocationTarget
        {
            LocationId = _shopLow, Year = 2026, PeriodNumber = 10, PeriodKind = TargetPeriodKind.Month,
            ValueTarget = 1000m, UpdatedById = Fiona, UpdatedAtUtc = at
        });
        _db.RepRangeTargets.Add(new RepRangeTarget
        {
            RepId = Colm.Id, RangeId = _summerRange, Year = 2026, PeriodNumber = 4,
            PeriodKind = TargetPeriodKind.Quarter, ValueTarget = 6000m, UpdatedById = Fiona, UpdatedAtUtc = at
        });
        await _db.SaveChangesAsync();
        int direct = await AddOrderAsync(_shopLow, Colm.Id, LocationOrderState.Pending, at, (_sunProduct, 32, 100, false));
        int range = await AddOrderAsync(_shopMid, Aoife.Id, LocationOrderState.Pending, at, (_sunProduct, 32, 100, false));
        int historical = await AddOrderAsync(_shopHigh, Colm.Id, LocationOrderState.Held, at, (_generalProduct, 32, 100, false));
        int none = await AddOrderAsync(_shopUntargeted, Colm.Id, LocationOrderState.Pending, at, (_generalProduct, 32, 100, false));
        await AddOrderAsync(_shopHigh, Colm.Id, LocationOrderState.Accepted, at.AddYears(-1), (_generalProduct, 10, 100, false));
        await AddOrderAsync(_shopHigh, Colm.Id, LocationOrderState.Pending, at.AddYears(-1), (_generalProduct, 20, 100, false));

        var baselines = await new LargeBaselineStore(_db).ReadAsync([direct, range, historical, none]);
        Assert.Equal(3, baselines.Count);
        Assert.Equal(new DateOnly(2026, 10, 1), baselines[direct].Month);
        Assert.Equal((BaselineSource.Location, 3.2m), (baselines[direct].Source, baselines[direct].Multiple));
        Assert.Equal((BaselineSource.Range, 1.6m), (baselines[range].Source, baselines[range].Multiple));
        Assert.Equal((BaselineSource.PriorYear, 3.2m), (baselines[historical].Source, baselines[historical].Multiple));
    }

    [Fact]
    public void LargeOrderThresholdUsesUnroundedRatio()
    {
        var baseline = new LargeBaseline(new DateOnly(2026, 10, 1), 1000m, 3000m, BaselineSource.Location);
        Assert.Null(HeadOfficeOrderStore.DescribeLarge(null));
        Assert.Null(HeadOfficeOrderStore.DescribeLarge(baseline));
        Assert.Equal("Large: 3.2× expected pace for October.",
            HeadOfficeOrderStore.DescribeLarge(baseline with { Gross = 3200m }));
    }

    [Fact]
    public async Task Should_PreferMonthOverQuarterAndHighestMultipleAmongOverlappingRanges_When_ReadingLargeBaselines()
    {
        var at = new DateTimeOffset(2026, 10, 15, 10, 0, 0, TimeSpan.Zero);
        int competingRange = (await new ProductRangeStore(_db)
            .CreateAsync("Overlap Range", new HashSet<Guid> { _sunProduct })).Range!.Id;

        _db.LocationTargets.AddRange(
            new LocationTarget
            {
                LocationId = _shopLow, Year = 2026, PeriodNumber = 4, PeriodKind = TargetPeriodKind.Quarter,
                ValueTarget = 9000m, UpdatedById = Fiona, UpdatedAtUtc = at
            },
            new LocationTarget
            {
                LocationId = _shopLow, Year = 2026, PeriodNumber = 10, PeriodKind = TargetPeriodKind.Month,
                ValueTarget = 1000m, UpdatedById = Fiona, UpdatedAtUtc = at
            });
        _db.RepRangeTargets.AddRange(
            new RepRangeTarget
            {
                RepId = Colm.Id, RangeId = _summerRange, Year = 2026, PeriodNumber = 4,
                PeriodKind = TargetPeriodKind.Quarter, ValueTarget = 6000m, UpdatedById = Fiona, UpdatedAtUtc = at
            },
            new RepRangeTarget
            {
                RepId = Colm.Id, RangeId = competingRange, Year = 2026, PeriodNumber = 4,
                PeriodKind = TargetPeriodKind.Quarter, ValueTarget = 3000m, UpdatedById = Fiona, UpdatedAtUtc = at
            },
            new RepRangeTarget
            {
                RepId = Colm.Id, RangeId = competingRange, Year = 2026, PeriodNumber = 10,
                PeriodKind = TargetPeriodKind.Month, ValueTarget = 500m, UpdatedById = Fiona, UpdatedAtUtc = at
            });
        await _db.SaveChangesAsync();

        int locOrder = await AddOrderAsync(_shopLow, Colm.Id, LocationOrderState.Pending, at, (_sunProduct, 20m, 100m, false));
        int overlapOrder = await AddOrderAsync(_shopMid, Aoife.Id, LocationOrderState.Pending, at, (_sunProduct, 20m, 100m, false));
        int priorOrder = await AddOrderAsync(_shopHigh, Colm.Id, LocationOrderState.Pending, at, (_generalProduct, 10m, 100m, false));
        await AddOrderAsync(_shopHigh, Colm.Id, LocationOrderState.Accepted, at.AddYears(-1), (_generalProduct, 5m, 100m, false));

        Dictionary<int, LargeBaseline> baselines = await new LargeBaselineStore(_db).ReadAsync([locOrder, overlapOrder, priorOrder]);
        Assert.Equal((BaselineSource.Location, 1000m, 2m),
            (baselines[locOrder].Source, baselines[locOrder].Expected, baselines[locOrder].Multiple));
        Assert.Equal((BaselineSource.Range, 500m, 4m),
            (baselines[overlapOrder].Source, baselines[overlapOrder].Expected, baselines[overlapOrder].Multiple));
        Assert.Equal((BaselineSource.PriorYear, 500m, 2m),
            (baselines[priorOrder].Source, baselines[priorOrder].Expected, baselines[priorOrder].Multiple));
    }

    [Fact]
    public async Task Should_ClassifyAllFiveCaptureRoles_When_ReadingTeamPerformance()
    {
        var calendar = new BusinessCalendar(_clock);
        var targets = new RepTargetStore(_db, new TargetRepFilter(_db, new ManagedAreaStore(_db)),
            new RepStore(_db), calendar, _clock);
        RepTargetSheet sheet = await targets.ReadSheetAsync(Fiona, [Aoife, Colm], null, true);
        DateTimeOffset now = _clock.GetUtcNow();
        DateOnly today = BusinessCalendar.DayOf(now);

        int ownOrder = await AddOrderAsync(_shopLow, Colm.Id, LocationOrderState.Accepted, now,
            (_sunProduct, 1m, 100m, false), attributedTo: Colm.Id);

        // Cover decision for _aoifeBranch by Colm.
        var absence = new PlannedAbsence
        {
            RepId = Aoife.Id, StartsOn = today.AddDays(-1), EndsOn = today.AddDays(2),
            ChangedById = Fiona, ChangedAtUtc = now.AddDays(-2)
        };
        var due = new VisitDue
        {
            LocationId = _aoifeBranch, StartsOn = today.AddDays(-1), EndsOn = today.AddDays(2),
            State = VisitDueState.Open, InheritedFromId = Aoife.Id
        };
        _db.PlannedAbsences.Add(absence);
        _db.VisitDues.Add(due);
        await _db.SaveChangesAsync();
        _db.AbsenceVisits.Add(new AbsenceVisit
        {
            AbsenceId = absence.Id, VisitDueId = due.Id, Decision = AbsenceDecision.Cover,
            CoveringRepId = Colm.Id, DecidedById = Fiona, DecidedAtUtc = now.AddHours(-2)
        });
        await _db.SaveChangesAsync();
        int coveringOrder = await AddOrderAsync(_aoifeBranch, Colm.Id, LocationOrderState.Accepted, now,
            (_sunProduct, 2m, 100m, false), attributedTo: Aoife.Id);

        // Specialist assignment on a separate location.
        int customer = await _db.Locations.Where(l => l.Id == _aoifeBranch).Select(l => l.CustomerId).SingleAsync();
        int specLoc = (await new CustomerStore(_db).AddLocationAsync(customer, "Spec Shop",
            await _db.Locations.Where(l => l.Id == _aoifeBranch).Select(l => l.TownId).SingleAsync())).Location!.Id;
        await _coverage.AssignAsync(new PlaceKey(CoverageLevel.Location, specLoc), Aoife, Fiona, [new ExpectedMove(null, 1)]);
        _db.SpecialistAssignments.Add(new SpecialistAssignment
        {
            RepId = Colm.Id, AssignedById = Fiona, AssignedAtUtc = now.AddDays(-1),
            Groups = [new SpecialistScopeGroup { CustomerId = customer, TownId = null }]
        });
        await _db.SaveChangesAsync();
        int specialistOrder = await AddOrderAsync(specLoc, Colm.Id, LocationOrderState.Accepted, now,
            (_sunProduct, 3m, 100m, false), attributedTo: Aoife.Id);

        // Multi-branch and Other captured by Aoife at Colm's locations.
        var multiOrder = new LocationOrder
        {
            LocationId = _shopMid, RepId = Aoife.Id, AttributedRepId = Colm.Id, OrderedById = _shopHigh,
            State = LocationOrderState.Accepted, CapturedAtUtc = now, SubmittedAtUtc = now, AcceptedAtUtc = now,
            Revision = 1,
            Lines = [new LocationOrderLine { ProductId = _generalProduct, Quantity = 1m, Unit = UnitOfMeasure.Each, UnitPrice = 100m }]
        };
        _db.LocationOrders.Add(multiOrder);
        await _db.SaveChangesAsync();
        int otherOrder = await AddOrderAsync(_shopHigh, Aoife.Id, LocationOrderState.Accepted, now,
            (_generalProduct, 1m, 100m, false), attributedTo: Colm.Id);

        TeamPerformance team = await new TeamPerformanceStore(_db, calendar).ReadAsync(sheet, captured: true);
        Dictionary<int, string> roles = team.Captures.ToDictionary(capture => capture.Id, capture => capture.Role);
        Assert.Equal("Own location", roles[ownOrder]);
        Assert.Equal("Covering", roles[coveringOrder]);
        Assert.Equal("Specialist", roles[specialistOrder]);
        Assert.Equal("Multi-branch", roles[multiOrder.Id]);
        Assert.Equal("Other", roles[otherOrder]);
    }

    [Fact]
    public async Task Should_RollUpOwnedMasterChainSortUntargetedLastAndFallbackToMonth_When_ReadingRepPerformance()
    {
        await _db.Locations.Where(l => l.Id == _shopMid)
            .ExecuteUpdateAsync(l => l.SetProperty(row => row.MasterLocationId, _shopLow));

        DateTimeOffset now = _clock.GetUtcNow();
        TargetPeriod month = TargetPeriod.CurrentMonth(BusinessCalendar.DayOf(now));
        _db.LocationTargets.AddRange(
            new LocationTarget
            {
                LocationId = _shopLow, PeriodKind = month.Kind, Year = month.Year, PeriodNumber = month.Number,
                ValueTarget = 1000m, UpdatedById = Fiona, UpdatedAtUtc = now
            },
            new LocationTarget
            {
                LocationId = _shopMid, PeriodKind = month.Kind, Year = month.Year, PeriodNumber = month.Number,
                ValueTarget = 500m, UpdatedById = Fiona, UpdatedAtUtc = now
            });
        await _db.SaveChangesAsync();

        await AddOrderAsync(_shopLow, Colm.Id, LocationOrderState.Accepted, now,
            (_sunProduct, 2m, 100m, false), attributedTo: Colm.Id);
        await AddOrderAsync(_shopMid, Colm.Id, LocationOrderState.Accepted, now,
            (_sunProduct, 3m, 100m, false), attributedTo: Colm.Id);

        // Passing null picks current month because only the month has a target.
        RepPerformanceView view = await _store.ReadAsync(Colm.Id, requestedPeriod: null);
        Assert.Equal(TargetPeriodKind.Month, view.Period.Kind);

        RepLocationPerformanceRow master = view.Locations.Single(row => row.LocationId == _shopLow);
        Assert.Equal(1, master.OwnedBranchCount);
        Assert.Equal(500m, master.ChainActualValue);
        Assert.Equal(1500m, master.ChainValueTarget);
        Assert.Equal(33.3m, master.ChainValuePercent);

        int untargetedIndex = view.Locations.ToList().FindIndex(row => row.LocationId == _shopUntargeted);
        int masterIndex = view.Locations.ToList().FindIndex(row => row.LocationId == _shopLow);
        Assert.True(masterIndex < untargetedIndex);
    }

    private async Task<int> AddOrderAsync(
        int locationId,
        string capturedBy,
        LocationOrderState state,
        DateTimeOffset at,
        (Guid ProductId, decimal Qty, decimal Price, bool IsFree) line,
        string? attributedTo = null,
        DespatchProgress despatched = DespatchProgress.None)
    {
        var order = new LocationOrder
        {
            LocationId = locationId,
            RepId = capturedBy,
            AttributedRepId = attributedTo,
            State = state,
            CapturedAtUtc = at,
            SubmittedAtUtc = state == LocationOrderState.Draft ? null : at,
            AcceptedAtUtc = state == LocationOrderState.Accepted ? at : null,
            Despatched = despatched,
            Revision = 1,
            Lines =
            [
                new LocationOrderLine
                {
                    ProductId = line.ProductId,
                    Quantity = line.Qty,
                    Unit = UnitOfMeasure.Each,
                    UnitPrice = line.Price,
                    IsFree = line.IsFree
                }
            ]
        };
        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();
        return order.Id;
    }
}

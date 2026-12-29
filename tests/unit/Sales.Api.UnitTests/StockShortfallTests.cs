using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.StockAllocation;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class StockShortfallTests : IAsyncLifetime
{
    // Wednesday 1 July 2026, 10:00 Irish time (09:00 UTC) — cut-off is 17:00 Irish time (16:00 UTC).
    private static readonly DateTimeOffset Morning = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _clock = new(Morning);
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private BusinessCalendar _calendar = null!;
    private OrderCutOff _cutOff = null!;
    private OrderAcceptanceStore _acceptance = null!;
    private OrderHoldStore _hold = null!;
    private HeadOfficeOrderStore _headOfficeOrders = null!;
    private ProductStockStore _stock = null!;
    private StockShortfallQueryService _shortfalls = null!;
    private DespatchStore _despatches = null!;
    private int _town;
    private int _location;
    private Guid _eachProduct;
    private Guid _kgProduct;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _calendar = new BusinessCalendar(_clock);
        _cutOff = TestCutOff.At(17, _clock);
        _acceptance = new OrderAcceptanceStore(_db, _cutOff, _clock);
        _hold = new OrderHoldStore(_db, _cutOff, _acceptance, _clock);
        _headOfficeOrders = new HeadOfficeOrderStore(_db, _cutOff, _calendar);
        _stock = new ProductStockStore(_db, _clock);
        _shortfalls = new StockShortfallQueryService(_db);
        _despatches = new DespatchStore(_db, _calendar, _clock);

        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        _town = (await geography.AddAsync("Arklow", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _location = (await customers.AddLocationAsync(customer, "Murphy's", _town)).Location!.Id;
        _db.Reps.Add(new Rep { Id = "rep-a", Name = "Aoife", FreePerMonth = 10 });
        await _db.SaveChangesAsync();

        var catalog = new CatalogStore(_db, _clock);
        _eachProduct = (await catalog.TryAddAsync("SUN-1", "SPF30", 10m)).Item!.Id;
        _kgProduct = (await catalog.TryAddAsync(
            "PWD-1", "Zinc Powder", 12m, measure: new ProductMeasure(UnitOfMeasure.Kilogram, 0.5m, 0.5m))).Item!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ValidateAndPersistOnHandStock_ByUnitOfMeasure()
    {
        Assert.Equal(SetOnHandStatus.NotFound, (await _stock.SetOnHandAsync(Guid.NewGuid(), 5m, "ho-1")).Status);
        Assert.Null(await _stock.FindStockAsync(Guid.NewGuid()));

        ProductStockState initial = (await _stock.FindStockAsync(_eachProduct))!;
        Assert.Null(initial.OnHand);
        Assert.Equal(0, initial.Revision);

        Assert.Equal(SetOnHandStatus.NotWhole, (await _stock.SetOnHandAsync(_eachProduct, 2.5m, "ho-1")).Status);

        SetOnHandResult savedEach = await _stock.SetOnHandAsync(_eachProduct, 10m, "ho-1");
        Assert.Equal(SetOnHandStatus.Saved, savedEach.Status);
        Assert.Equal(10m, savedEach.Stock!.OnHand);
        Assert.Equal(1, savedEach.Stock.Revision);

        SetOnHandResult updatedEach = await _stock.SetOnHandAsync(_eachProduct, 7m, "ho-2");
        Assert.Equal(SetOnHandStatus.Saved, updatedEach.Status);
        Assert.Equal(7m, updatedEach.Stock!.OnHand);
        Assert.Equal(2, updatedEach.Stock.Revision);

        SetOnHandResult savedKg = await _stock.SetOnHandAsync(_kgProduct, 12.5m, "ho-1");
        Assert.Equal(SetOnHandStatus.Saved, savedKg.Status);
        Assert.Equal(12.5m, savedKg.Stock!.OnHand);
    }

    [Fact]
    public async Task Should_RouteShortfallLinesAsOutstanding_AtCutOff_And_ClearAfterDespatchOrReplenishment()
    {
        await _stock.SetOnHandAsync(_eachProduct, 10m, "ho-1");
        int first = await AddOrderAsync(_location, LocationOrderState.Pending, (_eachProduct, UnitOfMeasure.Each, 8m));
        int second = await AddOrderAsync(_location, LocationOrderState.Pending, (_eachProduct, UnitOfMeasure.Each, 8m));

        // Before cut-off, shortfall is a preview (IsRouted = false) and not in Accepted pool yet.
        HeadOfficeOrderDetails pendingDetails = (await _headOfficeOrders.FindAsync(first))!;
        StockShortfallProduct preview = Assert.Single(pendingDetails.StockShortfalls);
        Assert.Equal((6m, 16m, 10m, false), (preview.ShortBy, preview.Demand, preview.OnHand, preview.IsRouted));
        Assert.Empty(await _shortfalls.ReadShortProductsAsync());

        // Cut-off accepts both orders keeping full quantities Outstanding.
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(2, await _acceptance.AcceptDueAsync());

        ShortProductSummary queued = Assert.Single(await _shortfalls.ReadShortProductsAsync());
        Assert.Equal((_eachProduct, 16m, 10m, 6m, 2, false),
            (queued.ProductId, queued.TotalOutstanding, queued.OnHand, queued.ShortBy, queued.WaitingOrderCount, queued.IsRunOut));

        StockShortfallProduct routed = Assert.Single((await _headOfficeOrders.FindAsync(first))!.StockShortfalls);
        Assert.Equal((6m, 16m, 10m, true), (routed.ShortBy, routed.Demand, routed.OnHand, routed.IsRouted));

        // Replenishing OnHand clears the shortfall live.
        await _stock.SetOnHandAsync(_eachProduct, 16m, "ho-1");
        Assert.Empty(await _shortfalls.ReadShortProductsAsync());
        Assert.Empty((await _headOfficeOrders.FindAsync(first))!.StockShortfalls);

        // Lowering OnHand again brings it back; full despatch of one order clears it.
        await _stock.SetOnHandAsync(_eachProduct, 10m, "ho-1");
        Assert.Single(await _shortfalls.ReadShortProductsAsync());
        int secondRev = (await _db.LocationOrders.AsNoTracking().SingleAsync(o => o.Id == second)).Revision;
        RecordDespatchResult despatched = await _despatches.RecordAsync(
            second,
            "ho-1",
            new NewDespatch(Guid.NewGuid(), secondRev, _calendar.Today, [new DespatchEntry(_eachProduct, 8m)]));
        Assert.Equal(RecordDespatchStatus.Done, despatched.Status);
        Assert.Empty(await _shortfalls.ReadShortProductsAsync());
        Assert.Empty((await _headOfficeOrders.FindAsync(first))!.StockShortfalls);
    }

    [Fact]
    public async Task Should_RemoveUnavailableKeepShortfallAndConvertProspect_AtCutOff()
    {
        Guid retired = (await new CatalogStore(_db, _clock).TryAddAsync("OLD-1", "Old Cream", 5m)).Item!.Id;
        await _stock.SetOnHandAsync(_eachProduct, 3m, "ho-1");

        var prospectCustomer = new Customer { Name = "New Shop", NormalizedName = "NEW SHOP", IsProspect = true };
        var prospectLocation = new Location
        {
            CustomerId = 0, Customer = prospectCustomer, TownId = _town, Name = "New Shop", NormalizedName = "NEW SHOP"
        };
        _db.Locations.Add(prospectLocation);
        await _db.SaveChangesAsync();
        _db.Prospects.Add(new Prospect
        {
            SubmissionId = Guid.NewGuid(), LeadId = null, RepId = "rep-a", Name = "New Shop", TownId = _town,
            Notes = null, LocationId = prospectLocation.Id, CreatedAtUtc = Morning
        });
        await _db.SaveChangesAsync();

        int order = await AddOrderAsync(
            prospectLocation.Id,
            LocationOrderState.Pending,
            (_eachProduct, UnitOfMeasure.Each, 5m),
            (retired, UnitOfMeasure.Each, 2m));
        await new ProductRetirementStore(_db, _clock).RetireAsync(retired);

        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(1, await _acceptance.AcceptDueAsync());

        // Prospect converted to Customer live.
        Assert.False(await _db.Customers.Where(c => c.Id == prospectCustomer.Id).Select(c => c.IsProspect).SingleAsync());

        // Unavailable line removed; shortfall line kept as Outstanding and routed.
        HeadOfficeOrderDetails details = (await _headOfficeOrders.FindAsync(order))!;
        Assert.Equal(LocationOrderState.Accepted, details.State);
        Assert.Equal(retired, Assert.Single(details.NotSupplied).ProductId);
        Assert.Equal(_eachProduct, Assert.Single(details.Lines).ProductId);
        StockShortfallProduct shortfall = Assert.Single(details.StockShortfalls);
        Assert.Equal((2m, 5m, 3m, true), (shortfall.ShortBy, shortfall.Demand, shortfall.OnHand, shortfall.IsRouted));
    }

    [Fact]
    public async Task Should_RouteOversoldRunOutWithoutProductStock_IncludingPublicOrders_And_UpdateOnDespatch()
    {
        await new ProductStore(_db, _clock).SetRunOutAsync(_eachProduct, 5m, UnitOfMeasure.Each);
        _db.Orders.Add(new Order
        {
            Id = Guid.NewGuid(),
            CustomerSubjectId = "cust-1",
            CatalogItemId = _eachProduct,
            ItemName = "SPF30",
            Quantity = 2m,
            Unit = UnitOfMeasure.Each,
            UnitPrice = 10m,
            TotalPrice = 20m,
            CreatedAtUtc = Morning
        });
        await _db.SaveChangesAsync();

        int first = await AddOrderAsync(_location, LocationOrderState.Pending, (_eachProduct, UnitOfMeasure.Each, 4m));
        int second = await AddOrderAsync(_location, LocationOrderState.Pending, (_eachProduct, UnitOfMeasure.Each, 2m));

        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(2, await _acceptance.AcceptDueAsync());

        // Accepted demand (6) + public order (2) - RunOutQuantity (5) = 3 oversold. Effective on hand = 6 - 3 = 3.
        ShortProductSummary queued = Assert.Single(await _shortfalls.ReadShortProductsAsync());
        Assert.Equal((6m, 3m, 3m, 2, true),
            (queued.TotalOutstanding, queued.OnHand, queued.ShortBy, queued.WaitingOrderCount, queued.IsRunOut));

        StockShortfallProduct routed = Assert.Single((await _headOfficeOrders.FindAsync(first))!.StockShortfalls);
        Assert.Equal((3m, 6m, 3m, true), (routed.ShortBy, routed.Demand, routed.OnHand, routed.IsRouted));

        // Partial despatch of 4 on first order leaves 2 outstanding (<= 3 oversold => effectiveOnHand 0, shortBy 2).
        int firstRev = (await _db.LocationOrders.AsNoTracking().SingleAsync(o => o.Id == first)).Revision;
        await _despatches.RecordAsync(
            first,
            "ho-1",
            new NewDespatch(Guid.NewGuid(), firstRev, _calendar.Today, [new DespatchEntry(_eachProduct, 4m)]));
        ShortProductSummary afterPartial = Assert.Single(await _shortfalls.ReadShortProductsAsync());
        Assert.Equal((2m, 0m, 2m, 1),
            (afterPartial.TotalOutstanding, afterPartial.OnHand, afterPartial.ShortBy, afterPartial.WaitingOrderCount));
        Assert.Empty((await _headOfficeOrders.FindAsync(first))!.StockShortfalls);
        Assert.Single((await _headOfficeOrders.FindAsync(second))!.StockShortfalls);

        // Despatching remaining 2 clears shortfall.
        int secondRev = (await _db.LocationOrders.AsNoTracking().SingleAsync(o => o.Id == second)).Revision;
        await _despatches.RecordAsync(
            second,
            "ho-1",
            new NewDespatch(Guid.NewGuid(), secondRev, _calendar.Today, [new DespatchEntry(_eachProduct, 2m)]));
        Assert.Empty(await _shortfalls.ReadShortProductsAsync());
    }

    [Fact]
    public async Task Should_RouteHeldOrderShortfallOnRelease_ExcludeCancelledAndRejected_And_OrderByPressure()
    {
        Guid untracked = (await new CatalogStore(_db, _clock).TryAddAsync("UNT-1", "Untracked", 3m)).Item!.Id;
        await _stock.SetOnHandAsync(_eachProduct, 2m, "ho-1");
        await _stock.SetOnHandAsync(_kgProduct, 1m, "ho-1");

        int held = await AddOrderAsync(_location, LocationOrderState.Pending, (_eachProduct, UnitOfMeasure.Each, 4m));
        int cancelled = await AddOrderAsync(_location, LocationOrderState.Cancelled, (_eachProduct, UnitOfMeasure.Each, 10m));
        int rejected = await AddOrderAsync(_location, LocationOrderState.Rejected, (_eachProduct, UnitOfMeasure.Each, 10m));
        Assert.Equal(OrderHoldDecisionStatus.Done, await _hold.HoldAsync(held, "ho-1", 0, "Credit query"));
        Assert.Equal(ReleaseOrderStatus.Accepted, await _hold.ReleaseAsync(held, 1));
        Assert.True(cancelled > 0 && rejected > 0);

        // Untracked product is never falsely flagged short.
        int untrackedOrder = await AddOrderAsync(
            _location, LocationOrderState.Accepted, (untracked, UnitOfMeasure.Each, 100m));
        Assert.Empty((await _headOfficeOrders.FindAsync(untrackedOrder))!.StockShortfalls);

        // Add two newer waiting orders for kgProduct so it has more waiting orders than eachProduct.
        _clock.Advance(TimeSpan.FromHours(1));
        await AddOrderAsync(_location, LocationOrderState.Accepted, (_kgProduct, UnitOfMeasure.Kilogram, 2m));
        await AddOrderAsync(_location, LocationOrderState.Accepted, (_kgProduct, UnitOfMeasure.Kilogram, 2m));

        IReadOnlyList<ShortProductSummary> ranked = await _shortfalls.ReadShortProductsAsync();
        Assert.Equal([_kgProduct, _eachProduct], ranked.Select(p => p.ProductId));
        Assert.Equal(4m, ranked[1].TotalOutstanding); // Cancelled & Rejected excluded.
    }

    [Fact]
    public async Task Should_OrderThreeShortProductsByWaitingOrderCountThenOldestAge_And_ExcludeNonShortProducts()
    {
        var catalog = new CatalogStore(_db, _clock);
        Guid twoOrders = (await catalog.TryAddAsync("ORD-2", "Two Waiting", 5m)).Item!.Id;
        Guid oneOlder = (await catalog.TryAddAsync("ORD-OLD", "One Older", 5m)).Item!.Id;
        Guid oneNewer = _kgProduct;
        Guid adequate = (await catalog.TryAddAsync("ORD-OK", "Adequate Stock", 5m)).Item!.Id;
        Guid untracked = (await catalog.TryAddAsync("ORD-NONE", "Untracked Stock", 5m)).Item!.Id;

        await _stock.SetOnHandAsync(twoOrders, 1m, "ho-1");
        await _stock.SetOnHandAsync(oneOlder, 1m, "ho-1");
        await _stock.SetOnHandAsync(oneNewer, 0.5m, "ho-1");
        await _stock.SetOnHandAsync(adequate, 10m, "ho-1");

        // Oldest waiting order is for oneOlder.
        await AddOrderAsync(_location, LocationOrderState.Accepted, (oneOlder, UnitOfMeasure.Each, 2m));

        // One hour later: oneNewer (decimal kg) and adequate / untracked.
        _clock.Advance(TimeSpan.FromHours(1));
        await AddOrderAsync(_location, LocationOrderState.Accepted,
            (oneNewer, UnitOfMeasure.Kilogram, 2.5m),
            (adequate, UnitOfMeasure.Each, 10m),
            (untracked, UnitOfMeasure.Each, 50m));

        // Two hours later: two waiting orders for twoOrders (newest timestamps, highest waiting-order count).
        _clock.Advance(TimeSpan.FromHours(1));
        await AddOrderAsync(_location, LocationOrderState.Accepted, (twoOrders, UnitOfMeasure.Each, 2m));
        await AddOrderAsync(_location, LocationOrderState.Accepted, (twoOrders, UnitOfMeasure.Each, 2m));

        IReadOnlyList<ShortProductSummary> ranked = await _shortfalls.ReadShortProductsAsync();
        Assert.Equal([twoOrders, oneOlder, oneNewer], ranked.Select(p => p.ProductId));
        Assert.Equal((4m, 1m, 3m, 2),
            (ranked[0].TotalOutstanding, ranked[0].OnHand, ranked[0].ShortBy, ranked[0].WaitingOrderCount));
        Assert.Equal((2.5m, 0.5m, 2m, 1),
            (ranked[2].TotalOutstanding, ranked[2].OnHand, ranked[2].ShortBy, ranked[2].WaitingOrderCount));
    }

    [Fact]
    public async Task Should_AddOrderAndSoftRemoveIncomingDeliveries_And_ProjectLiveIntoStockAndShortProducts()
    {
        Assert.Equal(AddIncomingStatus.NotFound,
            (await _stock.AddIncomingAsync(Guid.NewGuid(), 10m, new DateOnly(2026, 10, 28), null, "ho-1")).Status);
        Assert.Equal(AddIncomingStatus.NotWhole,
            (await _stock.AddIncomingAsync(_eachProduct, 2.5m, new DateOnly(2026, 10, 28), null, "ho-1")).Status);

        await _stock.SetOnHandAsync(_eachProduct, 120m, "ho-1");
        await AddOrderAsync(_location, LocationOrderState.Accepted, (_eachProduct, UnitOfMeasure.Each, 180m));

        AddIncomingResult later = await _stock.AddIncomingAsync(
            _eachProduct, 50m, new DateOnly(2026, 11, 5), "  PO-202  ", "ho-1");
        AddIncomingResult earlier = await _stock.AddIncomingAsync(
            _eachProduct, 200m, new DateOnly(2026, 10, 28), "   ", "ho-1");
        Assert.Equal(AddIncomingStatus.Saved, later.Status);
        Assert.Equal(AddIncomingStatus.Saved, earlier.Status);
        Assert.Equal("PO-202", later.Delivery!.Note);
        Assert.Null(earlier.Delivery!.Note);

        // Kilogram product supports decimal incoming delivery.
        AddIncomingResult kgIncoming = await _stock.AddIncomingAsync(
            _kgProduct, 45.5m, new DateOnly(2026, 10, 30), "Pallet B", "ho-1");
        Assert.Equal(AddIncomingStatus.Saved, kgIncoming.Status);
        Assert.Equal((45.5m, UnitOfMeasure.Kilogram), (kgIncoming.Delivery!.Quantity, kgIncoming.Delivery.Unit));

        ProductStockState state = (await _stock.FindStockAsync(_eachProduct))!;
        Assert.Equal((120m, 180m, 1), (state.OnHand, state.TotalOutstanding, state.WaitingOrderCount));
        Assert.Equal([earlier.Delivery.Id, later.Delivery.Id], state.Incoming.Select(d => d.Id));

        ShortProductSummary queued = Assert.Single(await _shortfalls.ReadShortProductsAsync());
        Assert.Equal((250m, new DateOnly(2026, 10, 28)), (queued.IncomingTotal, queued.NextIncomingOn));

        // Soft removal excludes the delivery immediately and refuses a second removal.
        Assert.True(await _stock.RemoveIncomingAsync(_eachProduct, earlier.Delivery.Id));
        Assert.False(await _stock.RemoveIncomingAsync(_eachProduct, earlier.Delivery.Id));

        ShortProductSummary afterRemove = Assert.Single(await _shortfalls.ReadShortProductsAsync());
        Assert.Equal((50m, new DateOnly(2026, 11, 5)), (afterRemove.IncomingTotal, afterRemove.NextIncomingOn));
        Assert.Single((await _stock.FindStockAsync(_eachProduct))!.Incoming);
    }

    private async Task<int> AddOrderAsync(
        int locationId,
        LocationOrderState state,
        params (Guid ProductId, UnitOfMeasure Unit, decimal Quantity)[] lines)
    {
        DateTimeOffset now = _clock.GetUtcNow();
        var order = new LocationOrder
        {
            LocationId = locationId,
            RepId = "rep-a",
            State = state,
            CapturedAtUtc = now,
            SubmittedAtUtc = now,
            AcceptedAtUtc = state == LocationOrderState.Accepted ? now : null
        };
        foreach ((Guid productId, UnitOfMeasure unit, decimal quantity) in lines)
        {
            order.Lines.Add(new LocationOrderLine
            {
                ProductId = productId,
                Quantity = quantity,
                Unit = unit,
                UnitPrice = 10m
            });
        }

        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();
        return order.Id;
    }
}

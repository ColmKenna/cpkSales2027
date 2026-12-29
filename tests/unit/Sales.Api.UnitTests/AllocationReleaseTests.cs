using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.StockAllocation;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class AllocationReleaseTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Morning = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _clock = new(Morning);
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private ProductStockStore _stock = null!;
    private AllocationViewService _views = null!;
    private AllocationReleaseStore _releases = null!;
    private DespatchStore _despatches = null!;
    private BusinessCalendar _calendar = null!;
    private int _location;
    private Guid _spf30;
    private Guid _kgProduct;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _calendar = new BusinessCalendar(_clock);
        _stock = new ProductStockStore(_db, _clock);
        _views = new AllocationViewService(_db, new StockShortfallQueryService(_db));
        _releases = new AllocationReleaseStore(_db, _views, _clock);
        _despatches = new DespatchStore(_db, _calendar, _clock);

        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Arklow", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Harbour Group"))!.Id;
        _location = (await customers.AddLocationAsync(customer, "Harbour Vet", town)).Location!.Id;
        _db.Reps.Add(new Rep { Id = "rep-a", Name = "Aoife", FreePerMonth = 10 });
        await _db.SaveChangesAsync();

        var catalog = new CatalogStore(_db, _clock);
        _spf30 = (await catalog.TryAddAsync("SPF-30", "SPF30", 10m)).Item!.Id;
        _kgProduct = (await catalog.TryAddAsync(
            "PWD-1", "Powder", 12m, measure: new ProductMeasure(UnitOfMeasure.Kilogram, 0.5m, 0.5m))).Item!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ReleaseBatchPartially_TrackPassedOver_And_KeepDespatchStatusInSync()
    {
        await _stock.SetOnHandAsync(_spf30, 120m, "ho-1");
        int first = await AddOrderAsync(Morning, (_spf30, UnitOfMeasure.Each, 80m));
        int second = await AddOrderAsync(Morning.AddHours(1), (_spf30, UnitOfMeasure.Each, 60m));
        int third = await AddOrderAsync(Morning.AddHours(2), (_spf30, UnitOfMeasure.Each, 40m));

        var subId = Guid.NewGuid();
        ReleaseAllocationResult released = await _releases.ReleaseAsync(
            _spf30, subId, "ho-1",
            [new ReleaseAllocationEntry(first, 80m), new ReleaseAllocationEntry(second, 40m), new ReleaseAllocationEntry(third, 0m)]);
        Assert.Equal(ReleaseAllocationStatus.Released, released.Status);
        Assert.Equal(120m, released.TotalReleased);

        // Idempotent retry does not double-deduct stock.
        ReleaseAllocationResult retry = await _releases.ReleaseAsync(
            _spf30, subId, "ho-1",
            [new ReleaseAllocationEntry(first, 80m), new ReleaseAllocationEntry(second, 40m), new ReleaseAllocationEntry(third, 0m)]);
        Assert.Equal((ReleaseAllocationStatus.Released, released.ReleaseId), (retry.Status, retry.ReleaseId));

        Assert.Equal(0m, (await _stock.FindStockAsync(_spf30))!.OnHand);

        // First order left waiting pool; second waits for 20; third waits for 40 and is marked WasPassedOver.
        AllocationView after = (await _views.ReadAllocationViewAsync(_spf30))!;
        Assert.Equal([second, third], after.Orders.Select(o => o.OrderId));
        Assert.Equal([20m, 40m], after.Orders.Select(o => o.Outstanding));
        Assert.Equal([false, true], after.Orders.Select(o => o.WasPassedOver));

        // Recording warehouse despatch of 40 on second order sets Accepted, partly despatched without double deducting waiting.
        RecordDespatchResult despatch = await _despatches.RecordAsync(
            second, "ho-1", new NewDespatch(Guid.NewGuid(), 0, _calendar.Today, [new DespatchEntry(_spf30, 40m)]));
        Assert.Equal(DespatchProgress.Part, despatch.Despatched);
        AllocationView afterDespatch = (await _views.ReadAllocationViewAsync(_spf30))!;
        Assert.Equal(20m, afterDespatch.Orders.Single(o => o.OrderId == second).Outstanding);

        // Subsequent release allocating > 0 to third order clears WasPassedOver.
        await _stock.SetOnHandAsync(_spf30, 10m, "ho-1");
        ReleaseAllocationResult secondRelease = await _releases.ReleaseAsync(
            _spf30, Guid.NewGuid(), "ho-1",
            [new ReleaseAllocationEntry(second, 0m), new ReleaseAllocationEntry(third, 10m)]);
        Assert.Equal(ReleaseAllocationStatus.Released, secondRelease.Status);
        AllocationView cleared = (await _views.ReadAllocationViewAsync(_spf30))!;
        Assert.True(cleared.Orders.Single(o => o.OrderId == second).WasPassedOver);
        Assert.False(cleared.Orders.Single(o => o.OrderId == third).WasPassedOver);
    }

    [Fact]
    public async Task Should_ReleaseSingleOrderWithoutPassingOverOthers_And_ConsumeIncomingPool()
    {
        await _stock.SetOnHandAsync(_kgProduct, 5m, "ho-1");
        AddIncomingResult inc = await _stock.AddIncomingAsync(_kgProduct, 10m, new DateOnly(2026, 10, 28), "PO-1", "ho-1");
        int first = await AddOrderAsync(Morning, (_kgProduct, UnitOfMeasure.Kilogram, 8.5m));
        int second = await AddOrderAsync(Morning.AddHours(1), (_kgProduct, UnitOfMeasure.Kilogram, 5m));

        ReleaseAllocationResult released = await _releases.ReleaseAsync(
            _kgProduct, Guid.NewGuid(), "ho-1",
            [new ReleaseAllocationEntry(first, 8.5m)],
            includeIncomingIds: [inc.Delivery!.Id],
            singleOrderId: first);
        Assert.Equal(ReleaseAllocationStatus.Released, released.Status);

        ProductStockState stock = (await _stock.FindStockAsync(_kgProduct))!;
        Assert.Equal(0m, stock.OnHand);
        Assert.Equal(6.5m, Assert.Single(stock.Incoming).Quantity);

        AllocationView after = (await _views.ReadAllocationViewAsync(_kgProduct))!;
        AllocationWaitingOrder remaining = Assert.Single(after.Orders);
        Assert.Equal(second, remaining.OrderId);
        Assert.False(remaining.WasPassedOver);
    }

    [Fact]
    public async Task Should_BlockClosedLocation_And_RunOutCapExceeded()
    {
        // Closed-location guard.
        await _stock.SetOnHandAsync(_spf30, 50m, "ho-1");
        int closedOrder = await AddOrderAsync(Morning, (_spf30, UnitOfMeasure.Each, 10m));
        _db.PermanentClosures.Add(new PermanentClosure
        {
            LocationId = _location, ClosedAtUtc = Morning.AddHours(1), ClosedById = "ho-1"
        });
        await _db.SaveChangesAsync();

        ReleaseAllocationResult blockedClosed = await _releases.ReleaseAsync(
            _spf30, Guid.NewGuid(), "ho-1", [new ReleaseAllocationEntry(closedOrder, 10m)]);
        Assert.Equal(ReleaseAllocationStatus.Blocked, blockedClosed.Status);
        Assert.Contains(blockedClosed.Preview!.Exceptions, e => e.Kind == ReleaseExceptionKind.LocationClosed);

        // Run-out cap guard (even when OnHand + Incoming exceed RunOutQuantity).
        await _db.PermanentClosures.ExecuteDeleteAsync();
        await new ProductStore(_db, _clock).SetRunOutAsync(_spf30, 10m, UnitOfMeasure.Each);
        int secondOrder = await AddOrderAsync(Morning.AddHours(2), (_spf30, UnitOfMeasure.Each, 10m));
        ReleaseAllocationResult blockedCap = await _releases.ReleaseAsync(
            _spf30, Guid.NewGuid(), "ho-1",
            [new ReleaseAllocationEntry(closedOrder, 10m), new ReleaseAllocationEntry(secondOrder, 10m)]);
        Assert.Equal(ReleaseAllocationStatus.Blocked, blockedCap.Status);
        Assert.Contains(blockedCap.Preview!.Exceptions, e => e.Kind == ReleaseExceptionKind.RunOutCapExceeded);

        ReleaseAllocationResult allowed = await _releases.ReleaseAsync(
            _spf30, Guid.NewGuid(), "ho-1",
            [new ReleaseAllocationEntry(closedOrder, 10m), new ReleaseAllocationEntry(secondOrder, 0m)]);
        Assert.Equal(ReleaseAllocationStatus.Released, allowed.Status);

        // Cap is now 0, so releasing anything further is blocked.
        ReleaseAllocationResult blockedZero = await _releases.ReleaseAsync(
            _spf30, Guid.NewGuid(), "ho-1",
            [new ReleaseAllocationEntry(secondOrder, 1m)], singleOrderId: secondOrder);
        Assert.Equal(ReleaseAllocationStatus.Blocked, blockedZero.Status);
        Assert.Contains(blockedZero.Preview!.Exceptions, e => e.Kind == ReleaseExceptionKind.RunOutCapExceeded);
    }

    private async Task<int> AddOrderAsync(
        DateTimeOffset at, params (Guid ProductId, UnitOfMeasure Unit, decimal Quantity)[] lines)
    {
        var order = new LocationOrder
        {
            LocationId = _location,
            RepId = "rep-a",
            State = LocationOrderState.Accepted,
            CapturedAtUtc = at,
            SubmittedAtUtc = at,
            AcceptedAtUtc = at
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

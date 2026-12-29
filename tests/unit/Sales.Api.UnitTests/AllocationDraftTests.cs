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

public sealed class AllocationDraftTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Morning = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _clock = new(Morning);
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private ProductStockStore _stock = null!;
    private StockShortfallQueryService _shortfalls = null!;
    private AllocationViewService _views = null!;
    private AllocationDraftStore _drafts = null!;
    private AllocationReleaseStore _releases = null!;
    private int _location;
    private Guid _spf30;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _stock = new ProductStockStore(_db, _clock);
        _shortfalls = new StockShortfallQueryService(_db);
        _views = new AllocationViewService(_db, _shortfalls);
        _drafts = new AllocationDraftStore(_db, _views, _clock);
        _releases = new AllocationReleaseStore(_db, _views, _clock);

        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Arklow", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Harbour Group"))!.Id;
        _location = (await customers.AddLocationAsync(customer, "Harbour Vet", town)).Location!.Id;
        _db.Reps.Add(new Rep { Id = "rep-a", Name = "Aoife", FreePerMonth = 10 });
        await _db.SaveChangesAsync();

        _spf30 = (await new CatalogStore(_db, _clock).TryAddAsync("SPF-30", "SPF30", 10m)).Item!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_SaveResumeSurfaceNewOrderAndBlockOverAllocatedDraft_UntilAdjustedAndReleased()
    {
        await _stock.SetOnHandAsync(_spf30, 120m, "ho-1");
        int first = await AddOrderAsync(Morning, 80m);
        int second = await AddOrderAsync(Morning.AddHours(1), 60m);

        // Save draft allocating 120 units (80 + 40).
        Assert.Equal(SaveDraftStatus.NotFound,
            (await _drafts.SaveDraftAsync(Guid.NewGuid(), "ho-1", [])).Status);
        Assert.Equal(SaveDraftStatus.NotWhole,
            (await _drafts.SaveDraftAsync(_spf30, "ho-1", [new ReleaseAllocationEntry(first, 1.5m)])).Status);
        Assert.Equal(SaveDraftStatus.ExceedsWaiting,
            (await _drafts.SaveDraftAsync(_spf30, "ho-1", [new ReleaseAllocationEntry(first, 99m)])).Status);

        SaveDraftResult saved = await _drafts.SaveDraftAsync(
            _spf30, "ho-1",
            [new ReleaseAllocationEntry(first, 80m), new ReleaseAllocationEntry(second, 40m)]);
        Assert.Equal(SaveDraftStatus.Saved, saved.Status);
        Assert.Equal(1, saved.Draft!.Revision);

        ShortProductSummary queueItem = Assert.Single(await _shortfalls.ReadShortProductsAsync());
        Assert.True(queueItem.HasDraft);
        Assert.NotNull(queueItem.DraftSavedAt);

        // Stock drops to 100 and a brand-new Waiting Order arrives.
        await _stock.SetOnHandAsync(_spf30, 100m, "ho-1");
        int arrivedLater = await AddOrderAsync(Morning.AddHours(2), 30m);

        AllocationView resumed = (await _views.ReadAllocationViewAsync(_spf30))!;
        Assert.True(resumed.HasDraft);
        Assert.Equal(1, resumed.NewOrdersSinceDraftCount);
        Assert.Equal((120m, 100m, true), (resumed.AllocatedTotal, resumed.PoolAvailable, resumed.IsOverAllocated));
        Assert.Equal([arrivedLater, first, second], resumed.Orders.Select(o => o.OrderId));
        Assert.True(resumed.Orders[0].IsNewSinceDraft);
        Assert.Equal(0m, resumed.Orders[0].DraftQuantity);
        Assert.Equal((80m, 40m), (resumed.Orders[1].DraftQuantity, resumed.Orders[2].DraftQuantity));

        // Releasing 120 against 100 is blocked.
        ReleaseAllocationResult blocked = await _releases.ReleaseAsync(
            _spf30, Guid.NewGuid(), "ho-1",
            [new ReleaseAllocationEntry(first, 80m), new ReleaseAllocationEntry(second, 40m), new ReleaseAllocationEntry(arrivedLater, 0m)]);
        Assert.Equal(ReleaseAllocationStatus.Blocked, blocked.Status);
        Assert.Contains(blocked.Preview!.Exceptions, e => e.Kind == ReleaseExceptionKind.OverAllocated);

        // Adjusting within 100 and releasing clears the draft.
        ReleaseAllocationResult released = await _releases.ReleaseAsync(
            _spf30, Guid.NewGuid(), "ho-1",
            [new ReleaseAllocationEntry(first, 80m), new ReleaseAllocationEntry(second, 20m), new ReleaseAllocationEntry(arrivedLater, 0m)]);
        Assert.Equal(ReleaseAllocationStatus.Released, released.Status);
        Assert.False((await _views.ReadAllocationViewAsync(_spf30))!.HasDraft);
    }

    [Fact]
    public async Task Should_UpdateDraftOnSingleOrderRelease_PersistIncomingPools_And_DiscardDraft()
    {
        await _stock.SetOnHandAsync(_spf30, 50m, "ho-1");
        AddIncomingResult inc = await _stock.AddIncomingAsync(_spf30, 100m, new DateOnly(2026, 10, 28), "PO-5", "ho-1");
        int first = await AddOrderAsync(Morning, 40m);
        int second = await AddOrderAsync(Morning.AddHours(1), 40m);

        await _drafts.SaveDraftAsync(
            _spf30, "ho-1",
            [new ReleaseAllocationEntry(first, 40m), new ReleaseAllocationEntry(second, 40m)],
            includeIncomingIds: [inc.Delivery!.Id]);

        AllocationView withIncoming = (await _views.ReadAllocationViewAsync(_spf30))!;
        Assert.Equal([inc.Delivery.Id], withIncoming.IncludedIncomingIds);
        Assert.Equal(150m, withIncoming.PoolAvailable);

        // Single-order release removes first order from draft while keeping second.
        ReleaseAllocationResult single = await _releases.ReleaseAsync(
            _spf30, Guid.NewGuid(), "ho-1",
            [new ReleaseAllocationEntry(first, 40m)],
            includeIncomingIds: [inc.Delivery.Id],
            singleOrderId: first);
        Assert.Equal(ReleaseAllocationStatus.Released, single.Status);

        AllocationView remaining = (await _views.ReadAllocationViewAsync(_spf30))!;
        Assert.True(remaining.HasDraft);
        Assert.Equal(second, Assert.Single(remaining.Orders).OrderId);
        Assert.Equal(40m, remaining.Orders[0].DraftQuantity);

        // Discard draft clears it cleanly.
        Assert.True(await _drafts.DiscardDraftAsync(_spf30));
        Assert.False((await _views.ReadAllocationViewAsync(_spf30))!.HasDraft);
        Assert.False(await _drafts.DiscardDraftAsync(Guid.NewGuid()));
    }

    private async Task<int> AddOrderAsync(DateTimeOffset at, decimal quantity)
    {
        var order = new LocationOrder
        {
            LocationId = _location,
            RepId = "rep-a",
            State = LocationOrderState.Accepted,
            CapturedAtUtc = at,
            SubmittedAtUtc = at,
            AcceptedAtUtc = at,
            Lines =
            [
                new LocationOrderLine
                {
                    ProductId = _spf30,
                    Quantity = quantity,
                    Unit = UnitOfMeasure.Each,
                    UnitPrice = 10m
                }
            ]
        };
        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();
        return order.Id;
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class OrderHoldStoreTests : IAsyncLifetime
{
    // Wednesday 1 July 2026, 10:00 Irish time (09:00 UTC) — cut-off is 17:00 Irish time (16:00 UTC).
    private static readonly DateTimeOffset Morning = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _clock = new(Morning);
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private OrderCutOff _cutOff = null!;
    private OrderAcceptanceStore _acceptance = null!;
    private OrderHoldStore _store = null!;
    private int _location;
    private Guid _product;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _cutOff = TestCutOff.At(17, _clock);
        _acceptance = new OrderAcceptanceStore(_db, _cutOff, _clock);
        _store = new OrderHoldStore(_db, _cutOff, _acceptance, _clock);

        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Arklow", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _location = (await customers.AddLocationAsync(customer, "Murphy's", town)).Location!.Id;
        _db.Reps.Add(new Rep { Id = "rep-a", Name = "Aoife", FreePerMonth = 10 });
        await _db.SaveChangesAsync();
        _product = (await new CatalogStore(_db, _clock).TryAddAsync("SUN-1", "SPF30", 10m)).Item!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_HoldPendingOrderAndPreventCutOffAcceptance()
    {
        int order = await AddOrderAsync(LocationOrderState.Pending, _product, 2m);
        Assert.Equal(OrderHoldDecisionStatus.Changed,
            await _store.HoldAsync(order, "ho-1", revision: 99, "Stale revision"));
        Assert.Equal(OrderHoldDecisionStatus.NotFound,
            await _store.HoldAsync(99999, "ho-1", revision: 0, "Missing"));

        Assert.Equal(OrderHoldDecisionStatus.Done,
            await _store.HoldAsync(order, "ho-1", revision: 0, "  Credit limit query  "));
        LocationOrder held = await _db.LocationOrders.AsNoTracking().SingleAsync(o => o.Id == order);
        Assert.Equal(LocationOrderState.Held, held.State);
        Assert.Equal("Credit limit query", held.HoldNote);
        Assert.Equal("ho-1", held.HeldById);
        Assert.Equal(1, held.Revision);

        // Cut-off passes and does NOT accept the Held order.
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0, await _acceptance.AcceptDueAsync());
        Assert.Equal(LocationOrderState.Held,
            (await _db.LocationOrders.AsNoTracking().SingleAsync(o => o.Id == order)).State);

        // Holding a second time is refused.
        Assert.Equal(OrderHoldDecisionStatus.Changed,
            await _store.HoldAsync(order, "ho-1", held.Revision, "Again"));
    }

    [Fact]
    public async Task Should_RefuseHoldAfterCutOffPasses()
    {
        int order = await AddOrderAsync(LocationOrderState.Pending, _product, 2m);
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(OrderHoldDecisionStatus.Changed,
            await _store.HoldAsync(order, "ho-1", revision: 0, "Too late"));
    }

    [Fact]
    public async Task Should_ReleaseHeldOrderConvertProspectAndCancelIfAllUnavailable()
    {
        int townId = await _db.Locations.Where(l => l.Id == _location).Select(l => l.TownId).SingleAsync();
        var prospectCustomer = new Customer { Name = "New Shop", NormalizedName = "NEW SHOP", IsProspect = true };
        var prospectLocation = new Location
        {
            CustomerId = 0, Customer = prospectCustomer, TownId = townId, Name = "New Shop", NormalizedName = "NEW SHOP"
        };
        _db.Locations.Add(prospectLocation);
        await _db.SaveChangesAsync();
        _db.Prospects.Add(new Prospect
        {
            SubmissionId = Guid.NewGuid(), LeadId = null, RepId = "rep-a", Name = "New Shop", TownId = townId,
            Notes = null, LocationId = prospectLocation.Id, CreatedAtUtc = Morning
        });
        await _db.SaveChangesAsync();

        int prospectOrder = await AddOrderAtAsync(prospectLocation.Id, LocationOrderState.Pending, _product, 2m);
        Assert.Equal(OrderHoldDecisionStatus.Done, await _store.HoldAsync(prospectOrder, "ho-1", 0, "Check details"));
        Assert.Equal(ReleaseOrderStatus.Changed, await _store.ReleaseAsync(prospectOrder, revision: 0));
        Assert.Equal(ReleaseOrderStatus.Accepted, await _store.ReleaseAsync(prospectOrder, revision: 1));
        Assert.False(await _db.Customers.Where(c => c.Id == prospectCustomer.Id).Select(c => c.IsProspect).SingleAsync());

        // All lines unavailable cancels on release.
        Guid retired = (await new CatalogStore(_db, _clock).TryAddAsync("OLD-1", "Old cream", 5m)).Item!.Id;
        int doomedOrder = await AddOrderAsync(LocationOrderState.Pending, retired, 1m);
        Assert.Equal(OrderHoldDecisionStatus.Done, await _store.HoldAsync(doomedOrder, "ho-1", 0, "Wait"));
        await new ProductRetirementStore(_db, _clock).RetireAsync(retired);
        Assert.Equal(ReleaseOrderStatus.CancelledAllUnavailable, await _store.ReleaseAsync(doomedOrder, revision: 1));
        Assert.Equal(LocationOrderState.Cancelled,
            (await _db.LocationOrders.AsNoTracking().SingleAsync(o => o.Id == doomedOrder)).State);
    }

    [Fact]
    public async Task Should_RejectPendingOrHeldOrderAndFreeRunOutAndAllowance()
    {
        await new ProductStore(_db, _clock).SetRunOutAsync(_product, 5m, UnitOfMeasure.Each);
        int order = await AddOrderAsync(LocationOrderState.Pending, _product, 4m, isFree: true);
        Assert.Equal(1m, (await _db.RunOutStocks().SingleAsync()).Remaining);

        Assert.Equal(OrderHoldDecisionStatus.Done, await _store.HoldAsync(order, "ho-1", 0, "Credit check"));
        Assert.Equal(1m, (await _db.RunOutStocks().SingleAsync()).Remaining);

        Assert.Equal(OrderHoldDecisionStatus.Done,
            await _store.RejectAsync(order, "ho-1", revision: 1, "  Credit limit exceeded  "));
        LocationOrder rejected = await _db.LocationOrders.AsNoTracking().SingleAsync(o => o.Id == order);
        Assert.Equal(LocationOrderState.Rejected, rejected.State);
        Assert.Equal("Credit limit exceeded", rejected.RejectionReason);
        Assert.Equal(5m, (await _db.RunOutStocks().SingleAsync()).Remaining);

        // Cannot reject an already-rejected order.
        Assert.Equal(OrderHoldDecisionStatus.Changed,
            await _store.RejectAsync(order, "ho-1", rejected.Revision, "Again"));
    }

    private Task<int> AddOrderAsync(LocationOrderState state, Guid product, decimal quantity, bool isFree = false) =>
        AddOrderAtAsync(_location, state, product, quantity, isFree);

    private async Task<int> AddOrderAtAsync(
        int locationId, LocationOrderState state, Guid product, decimal quantity, bool isFree = false)
    {
        var order = new LocationOrder
        {
            LocationId = locationId,
            RepId = "rep-a",
            State = state,
            CapturedAtUtc = Morning,
            SubmittedAtUtc = Morning,
            Lines =
            [
                new LocationOrderLine
                {
                    ProductId = product,
                    IsFree = isFree,
                    GivenOn = isFree ? DateOnly.FromDateTime(Morning.UtcDateTime) : null,
                    Quantity = quantity,
                    Unit = UnitOfMeasure.Each,
                    UnitPrice = isFree ? 0m : 10m
                }
            ]
        };
        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();
        return order.Id;
    }
}

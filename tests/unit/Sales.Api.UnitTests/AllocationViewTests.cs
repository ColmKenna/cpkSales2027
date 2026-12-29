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

public sealed class AllocationViewTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Morning = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _clock = new(Morning);
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private ProductStockStore _stock = null!;
    private AllocationViewService _views = null!;
    private BusinessCalendar _calendar = null!;
    private int _location;
    private Guid _spf30;
    private Guid _otherShort;
    private Guid _adequate;
    private Guid _kgProduct;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _calendar = new BusinessCalendar(_clock);
        _stock = new ProductStockStore(_db, _clock);
        _views = new AllocationViewService(_db, new StockShortfallQueryService(_db));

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
        _otherShort = (await catalog.TryAddAsync("ZNC-1", "Zinc Cream", 8m)).Item!.Id;
        _adequate = (await catalog.TryAddAsync("OK-1", "Soap", 4m)).Item!.Id;
        _kgProduct = (await catalog.TryAddAsync(
            "PWD-1", "Powder", 12m, measure: new ProductMeasure(UnitOfMeasure.Kilogram, 0.5m, 0.5m))).Item!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public void Should_ComputeTwoPassCompleteWhatYouCanProposedSplit()
    {
        Dictionary<int, decimal> split = StockQuantityCalculator.ComputeProposedSplit(
            100m, [(1, 60m), (2, 50m), (3, 30m)]);
        Assert.Equal(60m, split[1]);
        Assert.Equal(10m, split[2]);
        Assert.Equal(30m, split[3]);
    }

    [Fact]
    public async Task Should_PrioritizeSoleBlockersThenOldest_IncludeIncomingPools_And_IgnoreCancelledOrRejected()
    {
        Assert.Null(await _views.ReadAllocationViewAsync(Guid.NewGuid()));

        await _stock.SetOnHandAsync(_spf30, 120m, "ho-1");
        await _stock.SetOnHandAsync(_otherShort, 1m, "ho-1");
        await _stock.SetOnHandAsync(_adequate, 100m, "ho-1");

        // Order 1 (oldest): ALSO blocked by _otherShort -> NOT a Sole Blocker.
        int multiBlocked = await AddOrderAsync(LocationOrderState.Accepted, Morning,
            (_spf30, UnitOfMeasure.Each, 30m), (_otherShort, UnitOfMeasure.Each, 5m));
        // Orders 2, 3, 4 (newer): Sole Blockers (order 2 also has an adequate product; order 3 already had _otherShort despatched).
        int soleWithAdequate = await AddOrderAsync(LocationOrderState.Accepted, Morning.AddHours(1),
            (_spf30, UnitOfMeasure.Each, 40m), (_adequate, UnitOfMeasure.Each, 2m));
        int soleDespatchedOther = await AddOrderAsync(LocationOrderState.Accepted, Morning.AddHours(2),
            (_spf30, UnitOfMeasure.Each, 40m), (_otherShort, UnitOfMeasure.Each, 1m));
        var despatches = new DespatchStore(_db, _calendar, _clock);
        await despatches.RecordAsync(
            soleDespatchedOther, "ho-1",
            new NewDespatch(Guid.NewGuid(), 0, _calendar.Today, [new DespatchEntry(_otherShort, 1m)]));
        int soleThird = await AddOrderAsync(LocationOrderState.Accepted, Morning.AddHours(3),
            (_spf30, UnitOfMeasure.Each, 40m));
        // Order 5 (newest): also multi-blocked.
        int multiBlockedNewer = await AddOrderAsync(LocationOrderState.Accepted, Morning.AddHours(4),
            (_spf30, UnitOfMeasure.Each, 30m), (_otherShort, UnitOfMeasure.Each, 2m));

        // Cancelled & Rejected orders must be ignored.
        await AddOrderAsync(LocationOrderState.Cancelled, Morning.AddHours(-1), (_spf30, UnitOfMeasure.Each, 50m));
        await AddOrderAsync(LocationOrderState.Rejected, Morning.AddHours(-1), (_spf30, UnitOfMeasure.Each, 50m));

        AddIncomingResult incoming = await _stock.AddIncomingAsync(
            _spf30, 200m, new DateOnly(2026, 10, 28), "PO-1", "ho-1");

        AllocationView view = (await _views.ReadAllocationViewAsync(_spf30))!;
        Assert.Equal((180m, 120m, 60m, 120m, 3, 2),
            (view.TotalOutstanding, view.EffectiveOnHand, view.ShortBy, view.PoolAvailable,
                view.CompleteOrderCount, view.StillShortOrderCount));
        Assert.Equal([soleWithAdequate, soleDespatchedOther, soleThird, multiBlocked, multiBlockedNewer],
            view.Orders.Select(o => o.OrderId));
        Assert.Equal([true, true, true, false, false], view.Orders.Select(o => o.IsSoleBlocker));
        Assert.Equal([40m, 40m, 40m, 0m, 0m], view.Orders.Select(o => o.ProposedQuantity));

        // Including the Incoming 200 delivery raises pool to 320 -> all 5 orders complete.
        AllocationView withIncoming = (await _views.ReadAllocationViewAsync(_spf30, [incoming.Delivery!.Id]))!;
        Assert.Equal((320m, 5, 0), (withIncoming.PoolAvailable, withIncoming.CompleteOrderCount, withIncoming.StillShortOrderCount));
        Assert.Equal([incoming.Delivery.Id], withIncoming.IncludedIncomingIds);
    }

    [Fact]
    public async Task Should_SupportDecimalMeasureSplit_And_FlagPermanentlyClosedLocation()
    {
        await _stock.SetOnHandAsync(_kgProduct, 10.5m, "ho-1");
        int first = await AddOrderAsync(LocationOrderState.Accepted, Morning, (_kgProduct, UnitOfMeasure.Kilogram, 8.5m));
        int second = await AddOrderAsync(LocationOrderState.Accepted, Morning.AddHours(1), (_kgProduct, UnitOfMeasure.Kilogram, 5m));

        _db.PermanentClosures.Add(new PermanentClosure
        {
            LocationId = _location, ClosedAtUtc = Morning.AddHours(2), ClosedById = "ho-1"
        });
        await _db.SaveChangesAsync();

        AllocationView view = (await _views.ReadAllocationViewAsync(_kgProduct))!;
        Assert.Equal([first, second], view.Orders.Select(o => o.OrderId));
        Assert.Equal([8.5m, 2m], view.Orders.Select(o => o.ProposedQuantity));
        Assert.All(view.Orders, o => Assert.True(o.IsLocationClosed));
        Assert.Equal((1, 1), (view.CompleteOrderCount, view.StillShortOrderCount));
    }

    private async Task<int> AddOrderAsync(
        LocationOrderState state,
        DateTimeOffset at,
        params (Guid ProductId, UnitOfMeasure Unit, decimal Quantity)[] lines)
    {
        var order = new LocationOrder
        {
            LocationId = _location,
            RepId = "rep-a",
            State = state,
            CapturedAtUtc = at,
            SubmittedAtUtc = at,
            AcceptedAtUtc = state == LocationOrderState.Accepted ? at : null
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

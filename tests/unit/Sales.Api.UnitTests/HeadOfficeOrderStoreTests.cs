using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.StockAllocation;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class HeadOfficeOrderStoreTests : OrderingTestBase
{
    private const string Colm = "rep-colm";
    private static readonly DateTimeOffset Morning = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Morning);
    private HeadOfficeOrderStore _store = null!;
    private ProductStockStore _stock = null!;
    private AllocationReleaseStore _releases = null!;
    private int _shop;
    private Guid _product;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _store = new HeadOfficeOrderStore(_db, TestCutOff.At(17, _clock), new BusinessCalendar(_clock));
        _stock = new ProductStockStore(_db, _clock);
        _releases = new AllocationReleaseStore(
            _db, new AllocationViewService(_db, new StockShortfallQueryService(_db)), _clock);

        var geography = new GeographyStore(_db);
        int town = await geography.AddTownAsync("Arklow");
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(customer, "Murphy's Pharmacy", town)).Location!.Id;
        await new RepStore(_db).SaveAsync(new StaffMember(Colm, "Colm", null));
        _product = (await new CatalogStore(_db, _clock).TryAddAsync("BASE-1", "Base Cream", 10m)).Item!.Id;
    }

    [Fact]
    public async Task Should_PaginateHeldOrdersOldestFirstAndSubmittedOrdersNewestFirst_When_ListingWithCursor()
    {
        int draftId = await AddOrderAsync(LocationOrderState.Draft, null, null, _product);
        int heldOld = await AddOrderAsync(LocationOrderState.Held, Morning, Morning.AddHours(1), _product);
        int heldTieFirst = await AddOrderAsync(LocationOrderState.Held, Morning, Morning.AddHours(2), _product);
        int heldTieSecond = await AddOrderAsync(LocationOrderState.Held, Morning, Morning.AddHours(2), _product);

        HeadOfficeOrderList heldAll = (await _store.ListAsync(LocationOrderState.Held, after: null))!;
        Assert.Equal([heldOld, heldTieFirst, heldTieSecond], heldAll.Items.Select(item => item.Id));
        Assert.Null(heldAll.Next);

        HeadOfficeOrderList heldPage = (await _store.ListAsync(LocationOrderState.Held, after: heldOld))!;
        Assert.Equal([heldTieFirst, heldTieSecond], heldPage.Items.Select(item => item.Id));
        Assert.Null(await _store.ListAsync(LocationOrderState.Held, after: 999999));

        int pendingOld = await AddOrderAsync(LocationOrderState.Pending, Morning.AddMinutes(10), null, _product);
        int pendingTieFirst = await AddOrderAsync(LocationOrderState.Pending, Morning.AddMinutes(20), null, _product);
        int pendingTieSecond = await AddOrderAsync(LocationOrderState.Pending, Morning.AddMinutes(20), null, _product);

        HeadOfficeOrderList pendingAll = (await _store.ListAsync(LocationOrderState.Pending, after: null))!;
        Assert.Equal([pendingTieSecond, pendingTieFirst, pendingOld], pendingAll.Items.Select(item => item.Id));
        Assert.Null(await _store.ListAsync(LocationOrderState.Pending, after: draftId));

        // Cursor order remains usable after leaving the Pending state.
        await _db.LocationOrders.Where(o => o.Id == pendingTieSecond)
            .ExecuteUpdateAsync(o => o.SetProperty(order => order.State, LocationOrderState.Accepted));
        HeadOfficeOrderList pendingAfterMoved = (await _store.ListAsync(LocationOrderState.Pending, after: pendingTieSecond))!;
        Assert.Equal([pendingTieFirst, pendingOld], pendingAfterMoved.Items.Select(item => item.Id));

        // Lookahead trimming populates Next when more than 50 orders exist.
        var bulkOrders = Enumerable.Range(0, 50)
            .Select(index => new LocationOrder
            {
                LocationId = _shop, RepId = Colm, State = LocationOrderState.Pending,
                CapturedAtUtc = Morning, SubmittedAtUtc = Morning.AddSeconds(index),
                Lines = [new LocationOrderLine { ProductId = _product, Quantity = 1m, UnitPrice = 10m }]
            })
            .ToArray();
        _db.LocationOrders.AddRange(bulkOrders);
        await _db.SaveChangesAsync();

        HeadOfficeOrderList firstPage = (await _store.ListAsync(LocationOrderState.Pending, after: null))!;
        Assert.Equal(50, firstPage.Items.Count);
        Assert.Equal(firstPage.Items[^1].Id, firstPage.Next);
        HeadOfficeOrderList secondPage = (await _store.ListAsync(LocationOrderState.Pending, after: firstPage.Next))!;
        Assert.Equal(2, secondPage.Items.Count);
        Assert.Null(secondPage.Next);
    }

    [Fact]
    public async Task Should_ReturnNullForDraftAndEnrichSubmittedOrderWithSortedDistinctProducts_When_FindingOrder()
    {
        int draftId = await AddOrderAsync(LocationOrderState.Draft, null, null, _product);
        Assert.Null(await _store.FindAsync(draftId));
        Assert.Null(await _store.FindAsync(999999));

        var catalog = new CatalogStore(_db, _clock);
        Guid watchZ = (await catalog.TryAddAsync("WZ-1", "Zeta Watch", 10m)).Item!.Id;
        Guid watchA = (await catalog.TryAddAsync("WA-1", "Alpha Watch", 10m)).Item!.Id;
        Guid retired = (await catalog.TryAddAsync("RET-1", "Zeta Retired", 10m)).Item!.Id;
        Guid leftRange = (await catalog.TryAddAsync("LR-1", "Alpha Left Range", 10m)).Item!.Id;
        Guid runOutZ = (await catalog.TryAddAsync("RO-Z", "Zeta RunOut", 10m)).Item!.Id;
        Guid runOutA = (await catalog.TryAddAsync("RO-A", "Alpha RunOut", 10m)).Item!.Id;

        var products = new ProductStore(_db, _clock);
        await products.SetRunOutAsync(runOutZ, 1m, UnitOfMeasure.Each);
        await products.SetRunOutAsync(runOutA, 1m, UnitOfMeasure.Each);

        int pendingOrder = await AddOrderWithLinesAsync(
            LocationOrderState.Pending,
            Morning,
            new LocationOrderLine { ProductId = watchZ, Quantity = 1m, UnitPrice = 10m },
            new LocationOrderLine { ProductId = watchZ, Quantity = 1m, UnitPrice = 0m, IsFree = true },
            new LocationOrderLine { ProductId = watchA, Quantity = 1m, UnitPrice = 10m },
            new LocationOrderLine { ProductId = retired, Quantity = 1m, UnitPrice = 10m },
            new LocationOrderLine { ProductId = retired, Quantity = 1m, UnitPrice = 0m, IsFree = true },
            new LocationOrderLine { ProductId = leftRange, Quantity = 1m, UnitPrice = 10m },
            new LocationOrderLine { ProductId = runOutZ, Quantity = 5m, UnitPrice = 10m },
            new LocationOrderLine { ProductId = runOutZ, Quantity = 2m, UnitPrice = 0m, IsFree = true },
            new LocationOrderLine { ProductId = runOutA, Quantity = 4m, UnitPrice = 10m });

        await _db.CatalogItems.Where(item => item.Id == watchZ || item.Id == watchA)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.IsWatched, true));
        await _db.CatalogItems.Where(item => item.Id == retired)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.MarkedAs, ProductAvailability.Unavailable));
        await _db.CatalogItems.Where(item => item.Id == leftRange)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.HasLeftRange, true));

        HeadOfficeOrderDetails firstDetails = (await _store.FindAsync(pendingOrder))!;
        Assert.True(firstDetails.IsNewLocation);
        Assert.Equal([watchA, watchZ], firstDetails.WatchedProducts.Select(product => product.ProductId));
        Assert.Equal(
            [(leftRange, NotSuppliedReason.NoActiveRange), (retired, NotSuppliedReason.Retired)],
            firstDetails.UnavailableLines.Select(line => (line.ProductId, line.Reason)));
        Assert.Equal([runOutA, runOutZ], firstDetails.OversoldProducts.Select(product => product.ProductId));

        // Once an earlier accepted order exists, IsNewLocation becomes false.
        int acceptedOrder = await AddOrderWithLinesAsync(
            LocationOrderState.Accepted,
            Morning.AddMinutes(-10),
            new LocationOrderLine { ProductId = watchZ, Quantity = 2m, UnitPrice = 10m },
            new LocationOrderLine { ProductId = watchZ, Quantity = 1m, UnitPrice = 0m, IsFree = true },
            new LocationOrderLine { ProductId = watchA, Quantity = 2m, UnitPrice = 10m });
        await _db.LocationOrders.Where(o => o.Id == acceptedOrder)
            .ExecuteUpdateAsync(o => o.SetProperty(order => order.AcceptedAtUtc, Morning.AddMinutes(-5)));
        Assert.False((await _store.FindAsync(pendingOrder))!.IsNewLocation);

        // Unshipped warehouse releases are sorted by Name then Sku and deduplicated by ProductId.
        await _stock.SetOnHandAsync(watchZ, 10m, "ho-1");
        await _stock.SetOnHandAsync(watchA, 10m, "ho-1");
        Assert.Equal(ReleaseAllocationStatus.Released,
            (await _releases.ReleaseAsync(watchZ, Guid.NewGuid(), "ho-1", [new(acceptedOrder, 2m)])).Status);
        Assert.Equal(ReleaseAllocationStatus.Released,
            (await _releases.ReleaseAsync(watchA, Guid.NewGuid(), "ho-1", [new(acceptedOrder, 1m)])).Status);

        HeadOfficeOrderDetails acceptedDetails = (await _store.FindAsync(acceptedOrder))!;
        Assert.Equal([watchA, watchZ], acceptedDetails.WarehouseReleases.Select(release => release.ProductId));
    }

    [Fact]
    public async Task Should_ShowTheAddressOfTheLocationNow_When_FindingOrder()
    {
        int order = await AddOrderAsync(LocationOrderState.Accepted, Morning, null, _product);
        Assert.Null((await _store.FindAsync(order))!.Address);

        await _db.Locations.Where(l => l.Id == _shop)
            .ExecuteUpdateAsync(l => l.SetProperty(location => location.Address, "5 Ferrybank, Y14 X2R7"));

        HeadOfficeOrderDetails details = (await _store.FindAsync(order))!;
        Assert.Equal(("5 Ferrybank, Y14 X2R7", (OrderProspect?)null), (details.Address, details.Prospect));
    }

    private async Task<int> AddOrderAsync(
        LocationOrderState state, DateTimeOffset? submittedAt, DateTimeOffset? heldAt, Guid productId)
    {
        var order = new LocationOrder
        {
            LocationId = _shop, RepId = Colm, State = state,
            CapturedAtUtc = Morning.AddHours(-1), SubmittedAtUtc = submittedAt, HeldAtUtc = heldAt,
            Lines = [new LocationOrderLine { ProductId = productId, Quantity = 1m, UnitPrice = 10m }]
        };
        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();
        return order.Id;
    }

    private async Task<int> AddOrderWithLinesAsync(
        LocationOrderState state, DateTimeOffset submittedAt, params LocationOrderLine[] lines)
    {
        var order = new LocationOrder
        {
            LocationId = _shop, RepId = Colm, State = state,
            CapturedAtUtc = Morning.AddHours(-1), SubmittedAtUtc = submittedAt, Lines = lines
        };
        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();
        return order.Id;
    }
}

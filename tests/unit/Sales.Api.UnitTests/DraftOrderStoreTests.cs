using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class DraftOrderStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private DraftOrderStore _store = null!;
    private int _shop;
    private int _otherShop;
    private Guid _plasters;
    private Guid _gauze;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(customer, "Murphy's Pharmacy", town)).Location!.Id;
        _otherShop = (await customers.AddLocationAsync(customer, "Murphy's Annex", town)).Location!.Id;
        _coverage = new CoverageStore(_db, geography, new RepStore(_db), TimeProvider.System);
        await AssignAsync(_shop, Colm);
        await AssignAsync(_otherShop, Colm);
        var catalog = new CatalogStore(_db, TimeProvider.System);
        _plasters = (await catalog.TryAddAsync("PLA-1", "Fabric Plasters", 2m)).Item!.Id;
        _gauze = (await catalog.TryAddAsync("GAU-1", "Gauze", 3.5m)).Item!.Id;
        _store = StoreOn(_db);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_StartOneOrder_When_TheSameStartIsSentAgain()
    {
        Guid submission = Guid.NewGuid();

        int order = await StartAsync(submission, _plasters, 6);
        Assert.Equal(order, await StartAsync(submission, _plasters, 6));
        Assert.Equal(order, await StartAsync(submission, _gauze, 2));

        LocationOrder stored = await ReadStoredAsync(order);
        Assert.Equal((LocationOrderState.Draft, Colm, null, null),
            (stored.State, stored.RepId, stored.CallId, stored.SubmittedAtUtc));
        Assert.Equal(
            new (Guid, int, decimal?)[] { (_plasters, 6, null), (_gauze, 2, null) }.ToHashSet(),
            stored.Lines.Select(line => (line.ProductId, line.Quantity, line.UnitPrice)).ToHashSet());
        Assert.Equal(1, await _db.LocationOrders.CountAsync());
        Assert.NotEqual(order, await StartAsync(Guid.NewGuid(), _plasters, 1));
    }

    [Fact]
    public async Task Should_FixThePrices_When_TheOrderIsSubmitted()
    {
        int order = await StartAsync(Guid.NewGuid(), _plasters, 6);
        ReviewedLine[] reviewed = [new(_plasters, 6, 2m)];
        DateTimeOffset before = DateTimeOffset.UtcNow;

        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, reviewed));

        await SetPriceAsync(_plasters, 9m);
        LocationOrder stored = await ReadStoredAsync(order);
        Assert.Equal(LocationOrderState.Pending, stored.State);
        Assert.InRange(stored.SubmittedAtUtc!.Value, before, DateTimeOffset.UtcNow);
        Assert.Equal(2m, Assert.Single(stored.Lines).UnitPrice);

        // Repeating it is safe, even after the location moved. Anything else is too late.
        await AssignAsync(_shop, Aoife);
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, reviewed));
        Assert.Equal(DraftOrderStatus.Closed, await SubmitAsync(order, [new(_plasters, 7, 2m)]));
        Assert.Equal(DraftOrderStatus.Closed, await SetAsync(order, _plasters, 7));
        Assert.Equal(DraftOrderStatus.Closed, (await _store.RemoveLineAsync(_shop, Colm, order, _plasters)).Status);
        Assert.Equal(DraftOrderStatus.Closed, (await _store.ReadAsync(_shop, Colm, order)).Status);
        Assert.Equal(6, Assert.Single((await ReadStoredAsync(order)).Lines).Quantity);
    }

    [Fact]
    public async Task Should_NotSubmit_When_TheOrderIsNotWhatTheRepReviewed()
    {
        int order = await StartAsync(Guid.NewGuid(), _plasters, 6);
        await SetAsync(order, _gauze, 1);

        ReviewedLine[][] stale =
        [
            [new(_plasters, 6, 2m)],
            [new(_plasters, 5, 2m), new(_gauze, 1, 3.5m)],
            [new(_plasters, 6, 1.99m), new(_gauze, 1, 3.5m)]
        ];
        foreach (ReviewedLine[] lines in stale)
            Assert.Equal(DraftOrderStatus.Changed, await SubmitAsync(order, lines));

        LocationOrder stored = await ReadStoredAsync(order);
        Assert.Equal(LocationOrderState.Draft, stored.State);
        Assert.All(stored.Lines, line => Assert.Null(line.UnitPrice));
    }

    [Fact]
    public async Task Should_NotSubmitAnUnreviewedLine_When_ItIsAddedDuringTheSubmission()
    {
        int order = await StartAsync(Guid.NewGuid(), _plasters, 6);
        bool isFirst = true;
        await using OrderingDbContext db = _database.CreateContext(new BeforeSaveInterceptor(async () =>
        {
            if (isFirst)
            {
                isFirst = false;
                await SetAsync(order, _gauze, 1);
            }
        }));

        DraftOrderResult result = await StoreOn(db).SubmitAsync(_shop, Colm, order, [new(_plasters, 6, 2m)]);

        Assert.Equal(DraftOrderStatus.Changed, result.Status);
        LocationOrder stored = await ReadStoredAsync(order);
        Assert.Equal((LocationOrderState.Draft, 2), (stored.State, stored.Lines.Count));
    }

    [Fact]
    public async Task Should_RememberARemovedProduct_When_ItIsLow()
    {
        await AddCallAsync(DateTimeOffset.UtcNow, (_plasters, true));
        int order = await StartAsync(Guid.NewGuid(), _plasters, 6);

        for (int i = 0; i < 2; i++)
            Assert.Equal(DraftOrderStatus.Done, (await _store.RemoveLineAsync(_shop, Colm, order, _plasters)).Status);

        DraftOrder removed = await ReadAsync(order);
        Assert.Empty(removed.Lines);
        Assert.True(Assert.Single(removed.Low!.Items).WasRemoved);
        await SetAsync(order, _plasters, 3);
        DraftOrder added = await ReadAsync(order);
        Assert.Equal(3, Assert.Single(added.Lines).Quantity);
        Assert.False(Assert.Single(added.Low!.Items).WasRemoved);
    }

    [Fact]
    public async Task Should_TakeLowProductsFromTheRightCall_When_ThereAreSeveral()
    {
        Assert.Null((await ReadAsync(null)).Low);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int first = await AddCallAsync(now.AddDays(-1), (_plasters, true));
        await AddCallAsync(now, (_gauze, true), (_plasters, false));
        var onCall = new LocationOrder
        {
            LocationId = _shop, RepId = Colm, CallId = first, State = LocationOrderState.Draft, CapturedAtUtc = now
        };
        _db.LocationOrders.Add(onCall);
        await _db.SaveChangesAsync();

        Assert.Equal(_gauze, Assert.Single((await ReadAsync(null)).Low!.Items).Product.Id);
        Assert.Equal(_plasters, Assert.Single((await ReadAsync(onCall.Id)).Low!.Items).Product.Id);
    }

    [Fact]
    public async Task Should_SayWhatIsUsual_When_AQuantityIsMoreThanDouble()
    {
        await AddSubmittedAsync(10);
        int order = await StartAsync(Guid.NewGuid(), _plasters, 25);
        Assert.Null(Assert.Single((await ReadAsync(order)).Lines).UsualQuantity);

        await AddSubmittedAsync(12);
        await AddSubmittedAsync(900);

        // The middle of 10, 12 and 900. Twice that is still not a lot more.
        Assert.Equal(12, Assert.Single((await ReadAsync(order)).Lines).UsualQuantity);
        await SetAsync(order, _plasters, 24);
        Assert.Null(Assert.Single((await ReadAsync(order)).Lines).UsualQuantity);
    }

    [Fact]
    public async Task Should_HideTheProduct_When_ItIsRestrictedAfterItWasAdded()
    {
        await AddCallAsync(DateTimeOffset.UtcNow, (_plasters, true));
        int order = await StartAsync(Guid.NewGuid(), _plasters, 6);
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await new ProductStore(_db, TimeProvider.System).SetRestrictionGroupAsync(_plasters, group.Id);

        DraftOrder draft = await ReadAsync(order);
        Assert.Null(Assert.Single(draft.Lines).Product);
        Assert.Empty(draft.Low!.Items);
        Assert.Equal(DraftOrderStatus.ProductUnavailable, await SubmitAsync(order, [new(_plasters, 6, 2m)]));
        Assert.Equal(DraftOrderStatus.ProductUnavailable, await SetAsync(order, _plasters, 7));
        Assert.Equal(DraftOrderStatus.ProductUnavailable, (await _store.StartAsync(
            _shop, Colm, Guid.NewGuid(), new OrderEntry(_plasters, 1))).Status);
        Assert.Equal(DraftOrderStatus.Done, (await _store.RemoveLineAsync(_shop, Colm, order, _plasters)).Status);
    }

    [Fact]
    public async Task Should_RefuseTheOrder_When_ItIsNotTheRepsToChange()
    {
        int order = await StartAsync(Guid.NewGuid(), _plasters, 6);

        Assert.Equal(DraftOrderStatus.NotFound, (await _store.ReadAsync(_shop, Aoife, order)).Status);
        Assert.Equal(DraftOrderStatus.NotFound, (await _store.ReadAsync(_otherShop, Colm, order)).Status);
        Assert.Equal(DraftOrderStatus.NotFound, (await _store.SetLineAsync(
            _shop, Aoife, order, new OrderEntry(_plasters, 1))).Status);
        Assert.Equal(DraftOrderStatus.Closed, (await _store.ReadAsync(_shop, Aoife, null)).Status);

        await AssignAsync(_shop, Aoife);
        Assert.Equal(DraftOrderStatus.Closed, (await _store.ReadAsync(_shop, Colm, order)).Status);
        Assert.Equal(DraftOrderStatus.Closed, await SubmitAsync(order, [new(_plasters, 6, 2m)]));
        Assert.Equal(DraftOrderStatus.Closed, (await _store.StartAsync(
            _shop, Colm, Guid.NewGuid(), new OrderEntry(_plasters, 1))).Status);
    }

    [Fact]
    public async Task Should_RefuseAnotherProduct_When_TheOrderIsFull()
    {
        CatalogItem[] items = [.. Enumerable.Range(0, CallLimits.MaxOrderLines)
            .Select(i => CatalogItem.Create(Guid.NewGuid(), $"FULL-{i}", $"Item {i}", 1m))];
        _db.CatalogItems.AddRange(items);
        var order = new LocationOrder
        {
            LocationId = _shop, RepId = Colm, State = LocationOrderState.Draft, CapturedAtUtc = DateTimeOffset.UtcNow,
            Lines = [.. items.Select(item => new LocationOrderLine { ProductId = item.Id, Quantity = 1 })]
        };
        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();

        Assert.Equal(DraftOrderStatus.Full, await SetAsync(order.Id, _plasters, 1));
        Assert.Equal(DraftOrderStatus.Done, await SetAsync(order.Id, items[0].Id, 2));
    }

    private DraftOrderStore StoreOn(OrderingDbContext db) => new(
        db,
        new CoverageStore(db, new GeographyStore(db), new RepStore(db), TimeProvider.System),
        new RepProductStore(db),
        TimeProvider.System);

    private async Task<int> StartAsync(Guid submission, Guid product, int quantity)
    {
        DraftOrderResult result = await _store.StartAsync(_shop, Colm, submission, new OrderEntry(product, quantity));
        Assert.Equal(DraftOrderStatus.Done, result.Status);
        return result.OrderId!.Value;
    }

    private async Task<DraftOrderStatus> SetAsync(int order, Guid product, int quantity) =>
        (await _store.SetLineAsync(_shop, Colm, order, new OrderEntry(product, quantity))).Status;

    private async Task<DraftOrderStatus> SubmitAsync(int order, ReviewedLine[] lines) =>
        (await _store.SubmitAsync(_shop, Colm, order, lines)).Status;

    private async Task<DraftOrder> ReadAsync(int? order) => (await _store.ReadAsync(_shop, Colm, order)).Order!;

    private Task<LocationOrder> ReadStoredAsync(int order) =>
        _db.LocationOrders.AsNoTracking().Include(o => o.Lines).SingleAsync(o => o.Id == order);

    private Task SetPriceAsync(Guid product, decimal price) => _db.CatalogItems.Where(item => item.Id == product)
        .ExecuteUpdateAsync(item => item.SetProperty(i => i.UnitPrice, price));

    private async Task<int> AddCallAsync(DateTimeOffset at, params (Guid Product, bool IsLow)[] stock)
    {
        var call = new Call
        {
            SubmissionId = Guid.NewGuid(), LocationId = _shop, RepId = Colm, Channel = CallChannel.InPerson,
            CapturedAtUtc = at,
            StockLines = [.. stock.Select(s => new CallStockLine { ProductId = s.Product, Count = 1, IsLow = s.IsLow })]
        };
        _db.Calls.Add(call);
        await _db.SaveChangesAsync();
        return call.Id;
    }

    private async Task AddSubmittedAsync(int quantity)
    {
        _db.LocationOrders.Add(new LocationOrder
        {
            LocationId = _shop, RepId = Colm, State = LocationOrderState.Pending, CapturedAtUtc = DateTimeOffset.UtcNow,
            Lines = [new LocationOrderLine { ProductId = _plasters, Quantity = quantity }]
        });
        await _db.SaveChangesAsync();
    }

    private async Task AssignAsync(int location, string repId)
    {
        var place = new PlaceKey(CoverageLevel.Location, location);
        AssignmentImpact impact = (await _coverage.PreviewAsync(place, repId))!;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            place,
            new StaffMember(repId, repId, null),
            "manager",
            [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }
}

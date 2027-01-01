using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class DraftOrderStoreTests : OrderingTestBase
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";

    private CoverageStore _coverage = null!;
    private DraftOrderStore _store = null!;
    private int _shop;
    private int _otherShop;
    private Guid _plasters;
    private Guid _gauze;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        var geography = new GeographyStore(_db);
        int town = await geography.AddTownAsync("Rathdrum");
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
            new (Guid, decimal, decimal?)[] { (_plasters, 6, null), (_gauze, 2, null) }.ToHashSet(),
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
        Assert.Equal(6, Assert.Single((await ReadStoredAsync(order)).Lines).Quantity);
    }

    [Fact]
    public async Task Should_ListOnlyTheRepsOwnDrafts_When_SomeCanNoLongerBeSubmitted()
    {
        int submitted = await StartAsync(Guid.NewGuid(), _plasters, 6);
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(submitted, [new(_plasters, 6, 2m)]));
        int first = await StartAsync(Guid.NewGuid(), _plasters, 6);
        await SetAsync(first, _gauze, 1);
        int second = await StartAsync(Guid.NewGuid(), _gauze, 2);

        IReadOnlyList<WaitingDraft> drafts = await _store.ReadDraftsAsync(Colm);

        Assert.Equal([second, first], drafts.Select(draft => draft.Id));
        Assert.Equal([1, 2], drafts.Select(draft => draft.Products));
        Assert.All(drafts, draft => Assert.Equal(
            (_shop, "Murphy's Pharmacy", "Murphy Group", "Rathdrum", null, true),
            (draft.LocationId, draft.Location, draft.Customer, draft.Town, draft.OrderedBy, draft.CanContinue)));

        // Another rep who gets the Location doesn't see them, and the first can only delete them.
        await AssignAsync(_shop, Aoife);
        Assert.Empty(await _store.ReadDraftsAsync(Aoife));
        Assert.Equal([false, false], (await _store.ReadDraftsAsync(Colm)).Select(draft => draft.CanContinue));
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
    public async Task Should_KeepButNotRaiseALine_When_TheProductBecomesUnavailable()
    {
        Guid submission = Guid.NewGuid();
        int order = await StartAsync(submission, _plasters, 6);
        await MakeUnavailableAsync(_plasters);
        await MakeUnavailableAsync(_gauze);

        // What was ordered while it was on sale goes through. Nothing more can be ordered.
        Assert.Equal(DraftOrderStatus.ProductUnavailable, await SetAsync(order, _gauze, 1));
        Assert.Equal(DraftOrderStatus.ProductUnavailable, await SetAsync(order, _plasters, 7));
        Assert.Equal(DraftOrderStatus.ProductUnavailable,
            (await _store.StartAsync(_shop, Colm, Guid.NewGuid(), new OrderEntry(_gauze, 1))).Status);
        Assert.Equal(order, await StartAsync(submission, _plasters, 6));
        Assert.Equal(DraftOrderStatus.Done, await SetAsync(order, _plasters, 5));
        Assert.False(Assert.Single((await ReadAsync(order)).Lines).Product!.IsOrderable);
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, [new(_plasters, 5, 2m)]));

        Assert.Equal(DraftOrderStatus.ProductUnavailable, await SetPendingAsync(order, _gauze, 1, 3.5m));
        Assert.Equal(DraftOrderStatus.ProductUnavailable, await SetPendingAsync(order, _plasters, 6, null));
        Assert.Equal(DraftOrderStatus.Done, await SetPendingAsync(order, _plasters, 4, null));
        Assert.Equal(4, Assert.Single((await ReadStoredAsync(order)).Lines).Quantity);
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
    public async Task Should_RememberWhatALowProductWasReplacedWith_While_ThatIsOnTheOrder()
    {
        await AddCallAsync(DateTimeOffset.UtcNow, (_plasters, true));
        await MakeUnavailableAsync(_plasters);
        Guid submission = Guid.NewGuid();
        int order = 0;
        for (int i = 0; i < 2; i++)
            order = (await _store.StartAsync(_shop, Colm, submission, new OrderEntry(_gauze, 2), _plasters)).OrderId!.Value;
        Assert.Equal([_gauze], await ReadReplacementsAsync());

        // Changing the quantity on its own keeps it, and taking the replacement off forgets it.
        await SetAsync(order, _gauze, 3);
        Assert.Equal([_gauze], await ReadReplacementsAsync());
        await _store.RemoveLineAsync(_shop, Colm, order, _gauze);
        Assert.Empty(await ReadReplacementsAsync());
        await SetAsync(order, _gauze, 3);
        Assert.Empty(await ReadReplacementsAsync());

        // A product does not replace itself, or one that does not exist.
        foreach (Guid replaced in new[] { _gauze, Guid.NewGuid(), _plasters })
            Assert.Equal(DraftOrderStatus.Done, (await _store.SetLineAsync(
                new SetLineRequest(_shop, Colm, order, new OrderEntry(_gauze, 4), Replaces: replaced))).Status);
        Assert.Equal([_gauze], await ReadReplacementsAsync());
        Assert.Equal(1, await _db.OrderReplacements.CountAsync());
        await _store.DeleteAsync(_shop, Colm, order);
        Assert.Equal(0, await _db.OrderReplacements.CountAsync());

        async Task<IReadOnlyList<Guid>> ReadReplacementsAsync() =>
            Assert.Single((await ReadAsync(order)).Low!.Items).ReplacementIds;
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
    public async Task Should_KeepWhatWasLowOnTheFirstCall_When_TheLatestCallIsAFollowUp()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int first = await AddCallAsync(now.AddHours(-2), (_plasters, true));
        LowProducts alone = (await ReadAsync(null)).Low!;
        await AddFollowUpAsync(now.AddHours(-1), first, (_gauze, true));

        LowProducts both = (await ReadAsync(null)).Low!;
        Assert.Equal([_plasters, _gauze], both.Items.Select(low => low.Product.Id));
        Assert.Equal((alone.CalledAt, false, true), (both.CalledAt, alone.HasFollowUps, both.HasFollowUps));

        await AddFollowUpAsync(now, first, (_plasters, false));
        Assert.Equal(_gauze, Assert.Single((await ReadAsync(null)).Low!.Items).Product.Id);
    }

    [Fact]
    public async Task Should_SayWhatIsUsual_When_AQuantityIsMoreThanDouble()
    {
        await AddSubmittedAsync(10);
        int order = await StartAsync(Guid.NewGuid(), _plasters, 25);
        Assert.Null(Assert.Single((await ReadAsync(order)).Lines).UsualQuantity);

        await AddSubmittedAsync(12);
        await AddSubmittedAsync(900);

        // A cancelled order says nothing about what is usual.
        await AddSubmittedAsync(900, LocationOrderState.Cancelled);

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
            new SetLineRequest(_shop, Aoife, order, new OrderEntry(_plasters, 1)))).Status);
        Assert.Equal(DraftOrderStatus.Closed, (await _store.ReadAsync(_shop, Aoife, null)).Status);

        // Once the location is someone else's, the draft can only be deleted.
        await AssignAsync(_shop, Aoife);
        Assert.False((await ReadAsync(order)).CanEdit);
        Assert.Equal(DraftOrderStatus.Closed, await SetAsync(order, _plasters, 7));
        Assert.Equal(DraftOrderStatus.Closed, await SubmitAsync(order, [new(_plasters, 6, 2m)]));
        Assert.Equal(DraftOrderStatus.Closed, (await _store.StartAsync(
            _shop, Colm, Guid.NewGuid(), new OrderEntry(_plasters, 1))).Status);
        Assert.Equal(DraftOrderStatus.NotFound, (await _store.DeleteAsync(_shop, Aoife, order)).Status);
        Assert.Equal(DraftOrderStatus.Done, (await _store.DeleteAsync(_shop, Colm, order)).Status);
    }

    [Fact]
    public async Task Should_DeleteTheOrder_When_ItIsADraft()
    {
        int order = await StartAsync(Guid.NewGuid(), _plasters, 6);
        await SetAsync(order, _gauze, 1);
        await _store.RemoveLineAsync(_shop, Colm, order, _gauze);
        Assert.Equal(DraftOrderStatus.Closed, (await _store.CancelAsync(_shop, Colm, order)).Status);

        Assert.Equal(DraftOrderStatus.Done, (await _store.DeleteAsync(_shop, Colm, order)).Status);

        Assert.Equal(0, await _db.LocationOrders.CountAsync());
        Assert.Equal(0, await _db.LocationOrderLines.CountAsync());
        Assert.Equal(0, await _db.RemovedOrderLines.CountAsync());
        Assert.Equal(DraftOrderStatus.NotFound, (await _store.DeleteAsync(_shop, Colm, order)).Status);
    }

    [Fact]
    public async Task Should_KeepFixedPrices_When_APendingOrderIsEdited()
    {
        int order = await SubmitPlastersAsync();
        await SetPriceAsync(_plasters, 9m);

        // A new product is taken only at the price that the rep saw.
        Assert.Equal(DraftOrderStatus.Changed, await SetPendingAsync(order, _gauze, 1, null));
        Assert.Equal(DraftOrderStatus.Changed, await SetPendingAsync(order, _gauze, 1, 3m));
        Assert.Equal(DraftOrderStatus.Done, await SetPendingAsync(order, _gauze, 1, 3.5m));
        Assert.Equal(DraftOrderStatus.Done, await SetPendingAsync(order, _plasters, 8, 9m));

        await SetPriceAsync(_gauze, 9m);
        DraftOrder read = await ReadAsync(order);
        Assert.Equal((LocationOrderState.Pending, true), (read.State, read.CanEdit));
        Assert.Equal([(_plasters, 8, 2m), (_gauze, 1, 3.5m)],
            read.Lines.Select(line => (line.ProductId, line.Quantity, line.UnitPrice!.Value)));

        // The order always keeps a product, and one that comes back does so at today's price.
        Assert.Equal(DraftOrderStatus.Done, await RemovePendingAsync(order, _plasters));
        Assert.Equal(DraftOrderStatus.Done, await RemovePendingAsync(order, _plasters));
        Assert.Equal(DraftOrderStatus.LastLine, await RemovePendingAsync(order, _gauze));
        Assert.Equal(DraftOrderStatus.Done, await SetPendingAsync(order, _plasters, 1, 9m));
        LocationOrder stored = await ReadStoredAsync(order);
        Assert.Equal(LocationOrderState.Pending, stored.State);
        Assert.Equal(new[] { (_plasters, 9m), (_gauze, 3.5m) }.ToHashSet(),
            stored.Lines.Select(line => (line.ProductId, line.UnitPrice!.Value)).ToHashSet());
    }

    [Fact]
    public async Task Should_LetOnlyTheCapturingRepChangeIt_When_ThePendingOrderIsAtSomeoneElsesLocation()
    {
        int order = await SubmitPlastersAsync();
        await AssignAsync(_shop, Aoife);
        await AddCallAsync(DateTimeOffset.UtcNow, Aoife, (_gauze, true));

        Assert.Equal(DraftOrderStatus.NotFound, (await _store.ReadAsync(_shop, Aoife, order)).Status);
        Assert.Equal(DraftOrderStatus.NotFound, (await _store.CancelAsync(_shop, Aoife, order)).Status);
        Assert.Equal(DraftOrderStatus.NotFound, (await _store.SetLineAsync(
            new SetLineRequest(_shop, Aoife, order, new OrderEntry(_plasters, 1), LocationOrderState.Pending))).Status);

        // The other rep's call is not Colm's to see.
        Assert.Null((await ReadAsync(order)).Low);
        Assert.Equal(DraftOrderStatus.Done, await SetPendingAsync(order, _plasters, 7, null));
        Assert.Equal(DraftOrderStatus.Done, (await _store.CancelAsync(_shop, Colm, order)).Status);
    }

    [Theory]
    [InlineData("Accepted")]
    [InlineData("Cancelled")]
    public async Task Should_RefuseEveryChange_When_TheOrderIsClosed(string state)
    {
        int order = await SubmitPlastersAsync();
        LocationOrderState closed = Enum.Parse<LocationOrderState>(state);
        await SetStateAsync(order, closed);

        Assert.Equal(DraftOrderStatus.Closed, (await _store.ReadAsync(_shop, Colm, order)).Status);
        foreach (LocationOrderState seen in Enum.GetValues<LocationOrderState>())
        {
            Assert.Equal(DraftOrderStatus.Closed, (await _store.SetLineAsync(
                new SetLineRequest(_shop, Colm, order, new OrderEntry(_plasters, 9), seen, 2m))).Status);
            Assert.Equal(DraftOrderStatus.Closed,
                (await _store.RemoveLineAsync(_shop, Colm, order, _plasters, seen)).Status);
        }

        Assert.Equal(DraftOrderStatus.Closed, (await _store.DeleteAsync(_shop, Colm, order)).Status);

        // Repeating what was done already is safe.
        bool isCancelled = closed == LocationOrderState.Cancelled;
        Assert.Equal(isCancelled ? DraftOrderStatus.Done : DraftOrderStatus.Closed,
            (await _store.CancelAsync(_shop, Colm, order)).Status);
        Assert.Equal(isCancelled ? DraftOrderStatus.Closed : DraftOrderStatus.Done,
            await SubmitAsync(order, [new(_plasters, 6, 2m)]));
        LocationOrder stored = await ReadStoredAsync(order);
        Assert.Equal((closed, 6), (stored.State, Assert.Single(stored.Lines).Quantity));
    }

    [Fact]
    public async Task Should_RefuseTheEdit_When_TheOrderIsAcceptedMeanwhile()
    {
        int order = await SubmitPlastersAsync();
        await using OrderingDbContext db = _database.CreateContext(
            new BeforeSaveInterceptor(() => SetStateAsync(order, LocationOrderState.Accepted)));

        DraftOrderResult result = await StoreOn(db).SetLineAsync(
            new SetLineRequest(_shop, Colm, order, new OrderEntry(_plasters, 9), LocationOrderState.Pending));

        Assert.Equal(DraftOrderStatus.Closed, result.Status);
        LocationOrder stored = await ReadStoredAsync(order);
        Assert.Equal((LocationOrderState.Accepted, 6), (stored.State, Assert.Single(stored.Lines).Quantity));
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

    [Fact]
    public async Task Should_TakeOnlyTheMinimumAndWholeSteps_When_TheProductIsSoldByMeasure()
    {
        await SellByKilogramAsync(_gauze, 1m, 0.5m);

        foreach (decimal wrong in new[] { 0m, -1m, 0.5m, 1.2m, 1.0005m })
            Assert.Equal(DraftOrderStatus.QuantityNotAllowed, (await StartKilogramsAsync(wrong)).Status);
        Assert.Equal(DraftOrderStatus.QuantityNotAllowed, (await _store.StartAsync(
            _shop, Colm, Guid.NewGuid(), new OrderEntry(_plasters, 1.5m))).Status);
        Assert.False(await _db.LocationOrders.AnyAsync());

        int order = (await StartKilogramsAsync(1m)).OrderId!.Value;
        Assert.Equal(DraftOrderStatus.QuantityNotAllowed, await SetKilogramsAsync(order, 1.75m));
        Assert.Equal(DraftOrderStatus.Done, await SetKilogramsAsync(order, 2.5m));
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, [new(_gauze, 2.5m, 3.5m)]));
        LocationOrderLine line = Assert.Single((await ReadStoredAsync(order)).Lines);
        Assert.Equal((2.5m, UnitOfMeasure.Kilogram, 3.5m), (line.Quantity, line.Unit, line.UnitPrice));
    }

    [Fact]
    public async Task Should_NotTakeAQuantityInAnotherUnitThanTheRepSaw()
    {
        await SellByKilogramAsync(_gauze, 1m, 1m);
        Assert.Equal(DraftOrderStatus.Changed, (await _store.StartAsync(
            _shop, Colm, Guid.NewGuid(), new OrderEntry(_gauze, 6))).Status);
        int order = await StartAsync(Guid.NewGuid(), _plasters, 6);
        Assert.Equal(DraftOrderStatus.Changed, await SetAsync(order, _gauze, 6));
        Assert.Equal(_plasters, Assert.Single((await ReadStoredAsync(order)).Lines).ProductId);
    }

    [Fact]
    public async Task Should_AskForTheQuantityAgain_When_ADraftProductIsSoldDifferently()
    {
        int order = await StartAsync(Guid.NewGuid(), _gauze, 3);
        Assert.False(Assert.Single((await ReadAsync(order)).Lines).NeedsNewQuantity);
        await SellByKilogramAsync(_gauze, 1m, 0.5m);

        DraftOrderLine line = Assert.Single((await ReadAsync(order)).Lines);
        Assert.Equal((3m, UnitOfMeasure.Each, true), (line.Quantity, line.Unit, line.NeedsNewQuantity));
        Assert.Equal(DraftOrderStatus.Changed, await SubmitAsync(order, [new(_gauze, 3, 3.5m)]));

        Assert.Equal(DraftOrderStatus.Done, await SetKilogramsAsync(order, 1.5m));
        Assert.False(Assert.Single((await ReadAsync(order)).Lines).NeedsNewQuantity);

        // The same unit with another step can leave the quantity between two steps.
        await SellByKilogramAsync(_gauze, 1m, 1m);
        Assert.True(Assert.Single((await ReadAsync(order)).Lines).NeedsNewQuantity);
        Assert.Equal(DraftOrderStatus.Changed, await SubmitAsync(order, [new(_gauze, 1.5m, 3.5m)]));
        Assert.Equal(DraftOrderStatus.Done, await SetKilogramsAsync(order, 2m));
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, [new(_gauze, 2m, 3.5m)]));
    }

    [Fact]
    public async Task Should_KeepTheUnitOfASubmittedLine_When_TheProductIsSoldDifferently()
    {
        await SellByKilogramAsync(_gauze, 1m, 0.5m);
        int order = (await StartKilogramsAsync(2.5m)).OrderId!.Value;
        await SubmitAsync(order, [new(_gauze, 2.5m, 3.5m)]);
        await new ProductStore(_db, TimeProvider.System).SetMeasureAsync(_gauze, ProductMeasure.Each);

        DraftOrderLine line = Assert.Single((await ReadAsync(order)).Lines);
        Assert.Equal((2.5m, UnitOfMeasure.Kilogram, false), (line.Quantity, line.Unit, line.NeedsNewQuantity));
        Assert.Equal(ProductMeasure.AnyIn(UnitOfMeasure.Kilogram), line.Product!.Measure);

        Assert.Equal(DraftOrderStatus.Changed, await SetPendingAsync(order, _gauze, 3, null));
        Assert.Equal(DraftOrderStatus.Done, await SetKilogramsAsync(order, 1.25m, LocationOrderState.Pending));
        LocationOrderLine stored = Assert.Single((await ReadStoredAsync(order)).Lines);
        Assert.Equal((1.25m, UnitOfMeasure.Kilogram, 3.5m), (stored.Quantity, stored.Unit, stored.UnitPrice));
    }

    [Fact]
    public async Task Should_CompareOnlyTheSameUnit_When_ItSaysWhatIsUsual()
    {
        await AddSubmittedAsync(1);
        await AddSubmittedAsync(1);
        await SellByKilogramAsync(_plasters, 1m, 0.5m);
        int order = (await StartKilogramsAsync(20m, _plasters)).OrderId!.Value;

        Assert.Null(Assert.Single((await ReadAsync(order)).Lines).UsualQuantity);
    }

    [Fact]
    public async Task Should_CountWhatIsOrderedSinceRunOutBegan_When_ItSaysWhatRemains()
    {
        int earlier = await SubmitPlastersAsync();
        int draft = await StartAsync(Guid.NewGuid(), _plasters, 30);
        await AddSubmittedAsync(50, LocationOrderState.Accepted);
        ProductStore products = new(_db, TimeProvider.System);
        Assert.Null((await products.FindAsync(_plasters))!.RunOut);

        // What was submitted before does not come out of the quantity, and a draft takes nothing yet.
        await SetRunOutAsync(40);
        await AssertRemainingAsync(40m, ProductAvailability.RunOut);

        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(draft, [new(_plasters, 30, 2m)]));
        await AssertRemainingAsync(10m, ProductAvailability.RunOut);

        // Only what is added to the earlier order counts, and taking some off it gives nothing back.
        Assert.Equal(DraftOrderStatus.Done, await SetPendingAsync(earlier, _plasters, 9, null));
        await AssertRemainingAsync(7m, ProductAvailability.RunOut);
        Assert.Equal(DraftOrderStatus.Done, await SetPendingAsync(earlier, _plasters, 1, null));
        await AssertRemainingAsync(10m, ProductAvailability.RunOut);

        await new OrderStore(_db, TimeProvider.System).CreateAsync("customer", _plasters, "Fabric Plasters", 10m, 2m);
        await AssertRemainingAsync(0m, ProductAvailability.Unavailable);
        Assert.Equal(DraftOrderStatus.ProductUnavailable, (await _store.StartAsync(
            _shop, Colm, Guid.NewGuid(), new OrderEntry(_plasters, 1))).Status);

        // Accepting an order changes nothing, and cancelling one gives its quantity back.
        await SetStateAsync(draft, LocationOrderState.Accepted);
        await AssertRemainingAsync(0m, ProductAvailability.Unavailable);
        await SetStateAsync(draft, LocationOrderState.Cancelled);
        await AssertRemainingAsync(30m, ProductAvailability.RunOut);

        // A corrected quantity keeps what was ordered. Leaving run-out and starting again does not.
        await SetRunOutAsync(15);
        await AssertRemainingAsync(5m, ProductAvailability.RunOut);
        Assert.Equal(MarkProductStatus.Marked, await products.MarkAsync(_plasters, ProductAvailability.Active));
        Assert.Null((await products.FindAsync(_plasters))!.RunOut);
        await Task.Delay(20);
        await SetRunOutAsync(15);
        await AssertRemainingAsync(15m, ProductAvailability.RunOut);
    }

    [Fact]
    public async Task Should_TakeBothOrders_When_TogetherTheyAskForMoreThanRemains()
    {
        int first = await StartAsync(Guid.NewGuid(), _plasters, 30);
        int second = await StartAsync(Guid.NewGuid(), _plasters, 30);
        await SetRunOutAsync(40);

        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(first, [new(_plasters, 30, 2m)]));
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(second, [new(_plasters, 30, 2m)]));

        await AssertRemainingAsync(-20m, ProductAvailability.Unavailable);
    }

    [Fact]
    public async Task Should_KeepTheUnit_When_TheProductIsInRunOut()
    {
        await SellByKilogramAsync(_gauze, 1m, 0.5m);
        int order = (await StartKilogramsAsync(2.5m)).OrderId!.Value;
        await SubmitAsync(order, [new(_gauze, 2.5m, 3.5m)]);
        var products = new ProductStore(_db, TimeProvider.System);
        await products.SetMeasureAsync(_gauze, ProductMeasure.Each);

        Assert.Equal(SetRunOutStatus.UnitChanged, await products.SetRunOutAsync(_gauze, 4m, UnitOfMeasure.Kilogram));
        Assert.Equal(SetRunOutStatus.NotFound, await products.SetRunOutAsync(Guid.NewGuid(), 4m, UnitOfMeasure.Each));
        Assert.Equal(SetRunOutStatus.Set, await products.SetRunOutAsync(_gauze, 4m, UnitOfMeasure.Each));

        Assert.Equal(SetMeasureStatus.InRunOut, (await products.SetMeasureAsync(
            _gauze, new ProductMeasure(UnitOfMeasure.Kilogram, 1m, 1m))).Status);
        Assert.Equal(SetMeasureStatus.Set, (await products.SetMeasureAsync(_gauze, ProductMeasure.Each)).Status);

        // A line that is still in the old unit does not show or change what remains in the new one.
        Assert.Equal(DraftOrderStatus.Done, await SetKilogramsAsync(order, 2m, LocationOrderState.Pending));
        Assert.Equal(4m, (await products.FindAsync(_gauze))!.RunOut!.Remaining);
        RepProduct shown = Assert.Single((await ReadAsync(order)).Lines).Product!;
        Assert.Equal((ProductAvailability.RunOut, null), (shown.Availability, shown.RunOutRemaining));
    }

    private async Task SetRunOutAsync(decimal quantity) => Assert.Equal(SetRunOutStatus.Set,
        await new ProductStore(_db, TimeProvider.System).SetRunOutAsync(_plasters, quantity, UnitOfMeasure.Each));

    private async Task AssertRemainingAsync(decimal remaining, ProductAvailability availability)
    {
        ProductRecord read = (await new ProductStore(_db, TimeProvider.System).FindAsync(_plasters))!;
        Assert.Equal((remaining, availability), (read.RunOut!.Remaining, read.Availability));
        RepProduct seen = Assert.Single(await new RepProductStore(_db, TimeProvider.System).ReadAsync(Colm, [_plasters]));
        Assert.Equal((remaining, availability), (seen.RunOutRemaining!.Value, seen.Availability));
        PublicCatalogItem? listed = await new CatalogStore(_db, TimeProvider.System).FindByIdAsync(_plasters);
        Assert.Equal(remaining > 0m ? remaining : null, listed?.RunOutRemaining);
    }

    private Task SellByKilogramAsync(Guid product, decimal minimum, decimal step) =>
        new ProductStore(_db, TimeProvider.System)
            .SetMeasureAsync(product, new ProductMeasure(UnitOfMeasure.Kilogram, minimum, step));

    private Task<DraftOrderResult> StartKilogramsAsync(decimal quantity, Guid? product = null) => _store.StartAsync(
        _shop, Colm, Guid.NewGuid(), new OrderEntry(product ?? _gauze, quantity, UnitOfMeasure.Kilogram));

    private async Task<DraftOrderStatus> SetKilogramsAsync(
        int order, decimal quantity, LocationOrderState state = LocationOrderState.Draft) =>
        (await _store.SetLineAsync(
            new SetLineRequest(_shop, Colm, order, new OrderEntry(_gauze, quantity, UnitOfMeasure.Kilogram), state))).Status;

    private DraftOrderStore StoreOn(OrderingDbContext db) => new(
        db,
        new CoverageStore(db, new GeographyStore(db), new RepStore(db), TimeProvider.System),
        new RepProductStore(db, TimeProvider.System),
        TestCutOff.FarAway(),
        TimeProvider.System);

    private async Task<int> StartAsync(Guid submission, Guid product, int quantity)
    {
        DraftOrderResult result = await _store.StartAsync(_shop, Colm, submission, new OrderEntry(product, quantity));
        Assert.Equal(DraftOrderStatus.Done, result.Status);
        return result.OrderId!.Value;
    }

    private async Task<DraftOrderStatus> SetAsync(int order, Guid product, int quantity) =>
        (await _store.SetLineAsync(new SetLineRequest(_shop, Colm, order, new OrderEntry(product, quantity)))).Status;

    private async Task<int> SubmitPlastersAsync()
    {
        int order = await StartAsync(Guid.NewGuid(), _plasters, 6);
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, [new(_plasters, 6, 2m)]));
        return order;
    }

    private async Task<DraftOrderStatus> SetPendingAsync(int order, Guid product, int quantity, decimal? seenPrice) =>
        (await _store.SetLineAsync(
            new SetLineRequest(_shop, Colm, order, new OrderEntry(product, quantity), LocationOrderState.Pending, seenPrice))).Status;

    private async Task<DraftOrderStatus> RemovePendingAsync(int order, Guid product) =>
        (await _store.RemoveLineAsync(_shop, Colm, order, product, LocationOrderState.Pending)).Status;

    private Task SetStateAsync(int order, LocationOrderState state) => _db.LocationOrders.Where(o => o.Id == order)
        .ExecuteUpdateAsync(o => o.SetProperty(x => x.State, state).SetProperty(x => x.Revision, x => x.Revision + 1));

    private async Task<DraftOrderStatus> SubmitAsync(int order, ReviewedLine[] lines) =>
        (await _store.SubmitAsync(_shop, Colm, order, lines)).Status;

    private async Task<DraftOrder> ReadAsync(int? order) => (await _store.ReadAsync(_shop, Colm, order)).Order!;

    private Task<LocationOrder> ReadStoredAsync(int order) =>
        _db.LocationOrders.AsNoTracking().Include(o => o.Lines).SingleAsync(o => o.Id == order);

    private Task MakeUnavailableAsync(Guid product) => _db.CatalogItems.Where(item => item.Id == product)
        .ExecuteUpdateAsync(item => item.SetProperty(i => i.HasLeftRange, true));

    [Fact]
    public async Task Should_SaveUpdateAndClearOrderFlag_Until_CutOff()
    {
        int order = await StartAsync(Guid.NewGuid(), _plasters, 6);
        DraftOrder initial = await ReadAsync(order);
        Assert.False(initial.IsFlagged);
        Assert.Null(initial.FlagNote);

        // Flag draft with trimmed note, then clear by unflagging.
        Assert.Equal(DraftOrderStatus.Done,
            (await _store.SetFlagAsync(new OrderFlagRequest(_shop, Colm, order, true, "  Urgent delivery  "))).Status);
        DraftOrder flagged = await ReadAsync(order);
        Assert.True(flagged.IsFlagged);
        Assert.Equal("Urgent delivery", flagged.FlagNote);

        Assert.Equal(DraftOrderStatus.NotFound,
            (await _store.SetFlagAsync(new OrderFlagRequest(_shop, Aoife, order, false, null))).Status);
        Assert.Equal(DraftOrderStatus.Closed,
            (await _store.SetFlagAsync(new OrderFlagRequest(_shop, Colm, order, true, "Wrong state", LocationOrderState.Pending))).Status);

        Assert.Equal(DraftOrderStatus.Done,
            (await _store.SetFlagAsync(new OrderFlagRequest(_shop, Colm, order, false, "Ignored"))).Status);
        DraftOrder unflagged = await ReadAsync(order);
        Assert.False(unflagged.IsFlagged);
        Assert.Null(unflagged.FlagNote);

        // Flag pending order and update note to blank.
        Assert.Equal(DraftOrderStatus.Done, await SubmitAsync(order, [new(_plasters, 6, 2m)]));
        Assert.Equal(DraftOrderStatus.Done,
            (await _store.SetFlagAsync(new OrderFlagRequest(_shop, Colm, order, true, "Check credit", LocationOrderState.Pending))).Status);
        DraftOrder pendingFlagged = await ReadAsync(order);
        Assert.True(pendingFlagged.IsFlagged);
        Assert.Equal("Check credit", pendingFlagged.FlagNote);

        Assert.Equal(DraftOrderStatus.Done,
            (await _store.SetFlagAsync(new OrderFlagRequest(_shop, Colm, order, true, "   ", LocationOrderState.Pending))).Status);
        Assert.Null((await ReadAsync(order)).FlagNote);

        // Once accepted (or past cut-off), flagging is refused.
        await _db.LocationOrders.Where(o => o.Id == order)
            .ExecuteUpdateAsync(o => o.SetProperty(x => x.State, LocationOrderState.Accepted));
        Assert.Equal(DraftOrderStatus.Closed,
            (await _store.SetFlagAsync(new OrderFlagRequest(_shop, Colm, order, false, null, LocationOrderState.Pending))).Status);
    }

    [Fact]
    public async Task Should_AddOnlyMissingLinesAndPreserveExistingQuantities_When_BuyerAddsLines()
    {
        int customerId = await _db.Locations.Where(l => l.Id == _shop).Select(l => l.CustomerId).SingleAsync();
        int contactId = (await new ContactStore(_db).AddAsync(customerId, _shop, "Buyer")).Contact!.Id;
        Contact contact = await _db.Contacts.SingleAsync(c => c.Id == contactId);
        var buyer = new CustomerAccess
        {
            ContactId = contact.Id,
            Contact = contact,
            LocationId = _shop,
            Email = "buyer@example.org",
            RequestedBy = Colm,
            State = AccessState.Active,
            EmailSent = true
        };
        _db.CustomerAccesses.Add(buyer);
        await _db.SaveChangesAsync();

        Guid unavailable = (await new CatalogStore(_db, TimeProvider.System).TryAddAsync("DIS-1", "Old Item", 4m)).Item!.Id;

        DraftOrderResult first = await _store.AddLinesAsync(_shop, buyer, [new OrderEntry(_plasters, 4m)]);
        Assert.Equal(DraftOrderStatus.Done, first.Status);
        Assert.NotNull(first.OrderId);

        DraftOrderResult second = await _store.AddLinesAsync(
            _shop, buyer, [new OrderEntry(_plasters, 99m), new OrderEntry(_gauze, 3m)]);
        Assert.Equal(DraftOrderStatus.Done, second.Status);
        Assert.Equal(first.OrderId, second.OrderId);

        LocationOrder stored = await ReadStoredAsync(first.OrderId.Value);
        Assert.Equal(4m, stored.Lines.Single(l => l.ProductId == _plasters).Quantity);
        Assert.Equal(3m, stored.Lines.Single(l => l.ProductId == _gauze).Quantity);

        await MakeUnavailableAsync(unavailable);
        DraftOrderResult refused = await _store.AddLinesAsync(_shop, buyer, [new OrderEntry(unavailable, 2m)]);
        Assert.Equal(DraftOrderStatus.ProductUnavailable, refused.Status);
        Assert.Equal(2, (await ReadStoredAsync(first.OrderId.Value)).Lines.Count);
    }

    [Fact]
    public async Task Should_KeepRevisionUnchanged_When_NoOpChangeOccurs()
    {
        int order = await StartAsync(Guid.NewGuid(), _plasters, 6);
        int initialRevision = (await ReadStoredAsync(order)).Revision;

        Assert.Equal(DraftOrderStatus.Done, (await _store.RemoveLineAsync(_shop, Colm, order, _gauze)).Status);
        Assert.Equal(initialRevision, (await ReadStoredAsync(order)).Revision);

        Assert.Equal(DraftOrderStatus.Done, (await _store.SetFlagAsync(new OrderFlagRequest(_shop, Colm, order, false, null))).Status);
        Assert.Equal(initialRevision, (await ReadStoredAsync(order)).Revision);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Should_ReadPromotionsOnce_When_APaidLineChanges(bool isSubmitted, bool isRemoved)
    {
        LocationOrderState state = isSubmitted ? LocationOrderState.Pending : LocationOrderState.Draft;
        int order = await StartWithPromotionsAsync(isSubmitted);

        // A submitted order keeps its last line, so it needs another one for the Plasters to go.
        Assert.Equal(DraftOrderStatus.Done, isSubmitted
            ? await SetPendingAsync(order, _gauze, 1, 3.5m)
            : await SetAsync(order, _gauze, 1));
        var sql = new SqlCaptureInterceptor();
        await using OrderingDbContext db = _database.CreateContext(sql);

        DraftOrderResult result = isRemoved
            ? await StoreOn(db).RemoveLineAsync(_shop, Colm, order, _plasters, state)
            : await StoreOn(db).SetLineAsync(
                new SetLineRequest(_shop, Colm, order, new OrderEntry(_plasters, 1), state));

        // What the order had before the change still counts, although its promotions are read after it.
        Assert.Equal(DraftOrderStatus.Done, result.Status);
        Assert.Equal(["Spend 10", "Two for one"], result.LostOffers!.Select(offer => offer.Terms!.Name).Order());

        // One read is for the promotions that use lines, and the other for the spend thresholds.
        Assert.Equal((2, 1), (CountReads(sql, "Promotions"), CountReads(sql, "RangeProducts")));
    }

    [Fact]
    public async Task Should_NotReadPromotions_When_AnEditIsRefusedOrChangesNothing()
    {
        int order = await StartWithPromotionsAsync(isSubmitted: true);
        await MakeUnavailableAsync(_gauze);
        int revision = (await ReadStoredAsync(order)).Revision;
        var sql = new SqlCaptureInterceptor();
        await using OrderingDbContext db = _database.CreateContext(sql);
        DraftOrderStore store = StoreOn(db);

        Assert.Equal(DraftOrderStatus.ProductUnavailable, await SetAsync(_gauze, 1));
        Assert.Equal(DraftOrderStatus.LastLine, await RemoveAsync(_plasters));
        Assert.Equal(DraftOrderStatus.Done, await SetAsync(_plasters, 6));
        Assert.Equal(DraftOrderStatus.Done, await RemoveAsync(_gauze));

        Assert.Equal((0, 0), (CountReads(sql, "Promotions"), CountReads(sql, "RangeProducts")));
        Assert.Equal(revision, (await ReadStoredAsync(order)).Revision);

        async Task<DraftOrderStatus> SetAsync(Guid product, int quantity) => (await store.SetLineAsync(new SetLineRequest(
            _shop, Colm, order, new OrderEntry(product, quantity), LocationOrderState.Pending))).Status;

        async Task<DraftOrderStatus> RemoveAsync(Guid product) =>
            (await store.RemoveLineAsync(_shop, Colm, order, product, LocationOrderState.Pending)).Status;
    }

    /// <summary>Starts an order of 6 Plasters that earns an offer on a range and a spend threshold.</summary>
    private async Task<int> StartWithPromotionsAsync(bool isSubmitted)
    {
        int order = isSubmitted
            ? await SubmitPlastersAsync()
            : await StartAsync(Guid.NewGuid(), _plasters, 6);
        int range = (await new ProductRangeStore(_db).CreateAsync("First aid", new HashSet<Guid> { _plasters })).Range!.Id;
        var promotions = new PromotionStore(_db, TimeProvider.System);
        Assert.Equal(AddPromotionStatus.Added, (await promotions.AddAsync(new NewPromotion(
            "Two for one", null, range, 2m, UnitOfMeasure.Each, _gauze, 1m, UnitOfMeasure.Each, 0m, null))).Status);
        Assert.Equal(AddPromotionStatus.Added, (await promotions.AddSpendThresholdAsync("Spend 10", 10m, 1m)).Status);
        return order;
    }

    /// <summary>
    ///     Counts the queries that read a table's own rows. The extra commands of a split query select those of another table,
    ///     so they don't count.
    /// </summary>
    private static int CountReads(SqlCaptureInterceptor sql, string table) => sql.Commands.Count(command =>
        Regex.IsMatch(command, $"""^SELECT "(\w+)"\.[^\n]*\nFROM "{table}" AS "\1"\s"""));

    private Task SetPriceAsync(Guid product, decimal price) => _db.CatalogItems.Where(item => item.Id == product)
        .ExecuteUpdateAsync(item => item.SetProperty(i => i.UnitPrice, price));

    private Task<int> AddCallAsync(DateTimeOffset at, params (Guid Product, bool IsLow)[] stock) =>
        AddCallAsync(at, Colm, stock);

    private Task<int> AddCallAsync(DateTimeOffset at, string repId, params (Guid Product, bool IsLow)[] stock) =>
        AddCallAsync(at, repId, null, stock);

    private Task<int> AddFollowUpAsync(DateTimeOffset at, int original, params (Guid Product, bool IsLow)[] stock) =>
        AddCallAsync(at, Colm, original, stock);

    private async Task<int> AddCallAsync(
        DateTimeOffset at, string repId, int? followUpOf, (Guid Product, bool IsLow)[] stock)
    {
        var call = new Call
        {
            SubmissionId = Guid.NewGuid(), LocationId = _shop, RepId = repId, Channel = CallChannel.InPerson,
            CapturedAtUtc = at, FollowUpOfId = followUpOf,
            StockLines = [.. stock.Select(s => new CallStockLine { ProductId = s.Product, Count = 1, IsLow = s.IsLow })]
        };
        _db.Calls.Add(call);
        await _db.SaveChangesAsync();
        return call.Id;
    }

    private async Task AddSubmittedAsync(int quantity, LocationOrderState state = LocationOrderState.Pending)
    {
        _db.LocationOrders.Add(new LocationOrder
        {
            LocationId = _shop, RepId = Colm, State = state, CapturedAtUtc = DateTimeOffset.UtcNow,
            Lines = [new LocationOrderLine { ProductId = _plasters, Quantity = quantity }]
        });
        await _db.SaveChangesAsync();
    }

    private async Task AssignAsync(int location, string repId)
    {
        var place = new PlaceKey(CoverageLevel.Location, location);
        await _coverage.AssignFromPreviewAsync(place, new StaffMember(repId, repId, null));
    }
}

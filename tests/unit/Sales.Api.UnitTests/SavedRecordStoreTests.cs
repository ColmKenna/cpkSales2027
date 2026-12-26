using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using Sales.Platform.IntegrationTests;

namespace Sales.Api.UnitTests;

public sealed class SavedRecordStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";
    private static readonly DateTimeOffset Morning = new(2026, 7, 1, 9, 0, 0, TimeSpan.Zero);

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CoverageStore _coverage = null!;
    private SavedRecordStore _store = null!;
    private int _shop;
    private int _otherShop;
    private Guid _plasters;
    private Guid _gauze;
    private Guid _codeine;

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
        await new RepStore(_db).SaveAsync(new StaffMember(Colm, "Colm", null));
        await AssignAsync(_shop, Aoife);
        await AssignAsync(_otherShop, Aoife);
        var catalog = new CatalogStore(_db, TimeProvider.System);
        _plasters = (await catalog.TryAddAsync("PLA-1", "Fabric Plasters", 2m)).Item!.Id;
        _gauze = (await catalog.TryAddAsync("GAU-1", "Gauze", 3.5m)).Item!.Id;
        _codeine = (await catalog.TryAddAsync("COD-1", "Codeine", 5m)).Item!.Id;
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await _db.CatalogItems.Where(item => item.Id == _codeine)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, group.Id));
        _store = new SavedRecordStore(_db, _coverage, new RepProductStore(_db, TimeProvider.System), TestCutOff.At(17, Morning));
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ListWhatWasFoundFirst_When_TheCallIsRead()
    {
        int call = await AddCallAsync();

        SavedCallRecord saved = (await _store.ReadCallAsync(_shop, Colm, call))!;

        // Colm does not own the shop now, so only his own record is open to him.
        Assert.Equal(
            (call, false, CallChannel.InPerson, null, "Spring range", TimeSpan.FromHours(1)),
            (saved.Id, saved.IsAssigned, saved.Channel, saved.RepName, saved.PitchNotes, saved.At.Offset));
        Assert.Equal(Morning, saved.At);
        Assert.Equal("Murphy's Pharmacy", saved.Location.Name);
        Assert.Equal(
            [
                new SavedStockLine(_gauze, new SavedProduct("GAU-1", "Gauze"), 0, UnitOfMeasure.Each, true),
                new SavedStockLine(_codeine, null, 4, UnitOfMeasure.Each, false),
                new SavedStockLine(_plasters, new SavedProduct("PLA-1", "Fabric Plasters"), null, UnitOfMeasure.Each, false)
            ],
            saved.Stock);
    }

    [Fact]
    public async Task Should_LinkFollowUpsBothWays_When_TheReaderMaySeeThem()
    {
        int original = await AddCallAsync();
        int theirs = await AddFollowUpAsync(original, Aoife, 2);
        int mine = await AddFollowUpAsync(original, Colm, 1);

        SavedCallRecord first = (await _store.ReadCallAsync(_shop, Aoife, original))!;
        Assert.Equal((false, null), (first.IsFollowUp, first.Original));
        Assert.Equal([(mine, "Colm"), (theirs, null)], first.FollowUps.Select(call => (call.Id, call.RepName)));
        SavedCallRecord added = (await _store.ReadCallAsync(_shop, Aoife, theirs))!;
        Assert.True(added.IsFollowUp);
        Assert.Equal(new LinkedCall(original, CallChannel.InPerson, first.At, "Colm"), added.Original);
        Assert.Empty(added.FollowUps);

        // Colm does not own the shop now, so he is not shown what Aoife added.
        Assert.Equal(mine, Assert.Single((await _store.ReadCallAsync(_shop, Colm, original))!.FollowUps).Id);
        await AssignAsync(_shop, Colm);
        added = (await _store.ReadCallAsync(_shop, Aoife, theirs))!;
        Assert.Equal((true, null), (added.IsFollowUp, added.Original));
    }

    private async Task<int> AddFollowUpAsync(int original, string repId, int hours)
    {
        var call = new Call
        {
            SubmissionId = Guid.NewGuid(),
            LocationId = _shop,
            RepId = repId,
            Channel = CallChannel.Phone,
            CapturedAtUtc = Morning.AddHours(hours),
            FollowUpOfId = original,
            PitchNotes = "Forgot this"
        };
        _db.Calls.Add(call);
        await _db.SaveChangesAsync();
        return call.Id;
    }

    [Fact]
    public async Task Should_HideTheDraft_When_AnotherRepReadsTheCall()
    {
        int call = await AddCallAsync();
        int draft = await AddOrderAsync(LocationOrderState.Draft, call);
        int cancelled = await AddOrderAsync(LocationOrderState.Cancelled, call);

        Assert.Equal(
            [new RecordedOrder(draft, LocationOrderState.Draft), new(cancelled, LocationOrderState.Cancelled)],
            (await _store.ReadCallAsync(_shop, Colm, call))!.Orders);
        SavedCallRecord other = (await _store.ReadCallAsync(_shop, Aoife, call))!;
        Assert.Equal((true, "Colm"), (other.IsAssigned, other.RepName));
        Assert.Equal([new RecordedOrder(cancelled, LocationOrderState.Cancelled)], other.Orders);
    }

    [Theory]
    [InlineData(nameof(LocationOrderState.Pending))]
    [InlineData(nameof(LocationOrderState.Accepted))]
    [InlineData(nameof(LocationOrderState.Cancelled))]
    public async Task Should_KeepTheFixedPrices_When_ASubmittedOrderIsRead(string stateName)
    {
        LocationOrderState state = Enum.Parse<LocationOrderState>(stateName);
        int call = await AddCallAsync();
        int order = await AddOrderAsync(state, call);

        SavedOrderRecord saved = (await _store.ReadOrderAsync(_shop, Colm, order))!;

        Assert.Equal((state, null, new OrderCall(call, CallChannel.InPerson)), (saved.State, saved.RepName, saved.Call));
        Assert.Equal((Morning, Morning.AddMinutes(5)), (saved.TakenAt, saved.SubmittedAt!.Value));
        Assert.Equal(state == LocationOrderState.Pending, saved.CutOffAt is not null);
        Assert.Equal(
            [(new SavedProduct("PLA-1", "Fabric Plasters"), 6, 1.5m), (null, 2, 4m)],
            saved.Lines.Select(line => (line.Product, line.Quantity, line.UnitPrice)));
        Assert.All(saved.Lines, line => Assert.Empty(line.Despatches));
        Assert.Equal("Colm", (await _store.ReadOrderAsync(_shop, Aoife, order))!.RepName);
    }

    [Fact]
    public async Task Should_SayWhichPricesTheRepLowered_When_ASubmittedOrderIsRead()
    {
        int order = await AddOrderAsync(LocationOrderState.Accepted, null);
        _db.LocationOrderLines.Add(new LocationOrderLine
        {
            OrderId = order, ProductId = _plasters, Quantity = 1, UnitPrice = 0m, IsFree = true
        });
        await _db.SaveChangesAsync();
        await _db.LocationOrderLines.Where(line => line.OrderId == order && !line.IsFree)
            .ExecuteUpdateAsync(line => line
                .SetProperty(l => l.OverridePrice, l => l.UnitPrice)
                .SetProperty(l => l.OverrideReason, "Match the codeine offer")
                .SetProperty(l => l.PriceBeforeOverride, 5m));

        SavedOrderRecord saved = (await _store.ReadOrderAsync(_shop, Colm, order))!;

        // The reason can name a product that the reader may not see, so it goes with the name.
        Assert.Equal(
            [
                (_plasters, false, new SavedOverride(5m, "Match the codeine offer")),
                (_plasters, true, null),
                (_codeine, false, new SavedOverride(5m, null))
            ],
            saved.Lines.Select(line => (line.ProductId, line.IsFree, line.Override)));
    }

    [Fact]
    public async Task Should_SayWhatWasNotSupplied_When_AnOrderLostProductsAtItsCutOff()
    {
        DateTimeOffset cutOff = Morning.AddHours(7);
        int whole = await AddOrderAsync(LocationOrderState.Accepted, null);
        int order = await AddOrderAsync(LocationOrderState.Accepted, null);
        _db.NotSuppliedLines.AddRange(new[] { _codeine, _gauze }.Select(product => new NotSuppliedLine
        {
            OrderId = order, ProductId = product, Quantity = 3, Unit = UnitOfMeasure.Each, UnitPrice = 2m,
            Reason = NotSuppliedReason.NoActiveRange, RemovedAtUtc = cutOff
        }));
        await _db.SaveChangesAsync();
        await AddCallAsync();
        Assert.Null((await _store.ReadOrderAsync(_shop, Colm, whole))!.NotSupplied);

        SavedOrderRecord saved = (await _store.ReadOrderAsync(_shop, Colm, order))!;
        Assert.Equal((null, null), (saved.NotSupplied!.ToldAt, saved.NotSupplied.SettledAt));
        Assert.Equal(
            [
                new RepNotSuppliedLine(
                    _gauze, new SavedProduct("GAU-1", "Gauze"), 3, UnitOfMeasure.Each, NotSuppliedReason.NoActiveRange),
                new RepNotSuppliedLine(_codeine, null, 3, UnitOfMeasure.Each, NotSuppliedReason.NoActiveRange)
            ],
            saved.NotSupplied.Lines);
        Assert.Equal(2, saved.Lines.Count);

        // The location's rep now sees what the other one said, and the first call after the cut-off settles it.
        await _db.NotSuppliedLines.ExecuteUpdateAsync(line => line.SetProperty(l => l.ToldAtUtc, cutOff.AddHours(1)));
        await AddCallAsync(cutOff.AddDays(2));
        await AddCallAsync(cutOff.AddDays(1));
        SavedNotSupplied settled = (await _store.ReadOrderAsync(_shop, Aoife, order))!.NotSupplied!;
        Assert.Equal((cutOff.AddHours(1), cutOff.AddDays(1)), (settled.ToldAt!.Value, settled.SettledAt!.Value));
        Assert.Equal(TimeSpan.FromHours(1), settled.SettledAt.Value.Offset);
    }

    [Fact]
    public async Task Should_FindNothing_When_TheRecordIsNotTheReadersToSee()
    {
        int call = await AddCallAsync();
        int order = await AddOrderAsync(LocationOrderState.Pending, null);
        int draft = await AddOrderAsync(LocationOrderState.Draft, null);
        Assert.Null((await _store.ReadOrderAsync(_shop, Colm, order))!.Call);

        Assert.Null(await _store.ReadOrderAsync(_shop, Colm, draft));
        Assert.Null(await _store.ReadOrderAsync(_shop, Aoife, draft));

        // Aoife owns the other shop too, but nothing was recorded there.
        Assert.Null(await _store.ReadCallAsync(_otherShop, Aoife, call));
        Assert.Null(await _store.ReadOrderAsync(_otherShop, Aoife, order));

        await AssignAsync(_shop, Colm);
        Assert.Null(await _store.ReadCallAsync(_shop, Aoife, call));
        Assert.Null(await _store.ReadOrderAsync(_shop, Aoife, order));
    }

    private async Task AssignAsync(int location, string repId)
    {
        var place = new PlaceKey(CoverageLevel.Location, location);
        AssignmentImpact impact = (await _coverage.PreviewAsync(place, repId))!;
        Assert.Equal(AssignStatus.Assigned, await _coverage.AssignAsync(
            place,
            new StaffMember(repId, repId == Colm ? "Colm" : "Aoife", null),
            "manager",
            [.. impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count))]));
    }

    private async Task<int> AddCallAsync(DateTimeOffset? at = null)
    {
        var call = new Call
        {
            SubmissionId = Guid.NewGuid(),
            LocationId = _shop,
            RepId = Colm,
            Channel = CallChannel.InPerson,
            CapturedAtUtc = at ?? Morning,
            PitchNotes = "Spring range",
            StockLines =
            [
                new CallStockLine { ProductId = _plasters, Count = null, IsLow = false },
                new CallStockLine { ProductId = _codeine, Count = 4, IsLow = false },
                new CallStockLine { ProductId = _gauze, Count = 0, IsLow = true }
            ]
        };
        _db.Calls.Add(call);
        await _db.SaveChangesAsync();
        return call.Id;
    }

    private async Task<int> AddOrderAsync(LocationOrderState state, int? callId)
    {
        bool isSubmitted = state != LocationOrderState.Draft;
        var order = new LocationOrder
        {
            LocationId = _shop,
            RepId = Colm,
            CallId = callId,
            State = state,
            CapturedAtUtc = Morning,
            SubmittedAtUtc = isSubmitted ? Morning.AddMinutes(5) : null,
            Lines =
            [
                new LocationOrderLine { ProductId = _codeine, Quantity = 2, UnitPrice = isSubmitted ? 4m : null },
                new LocationOrderLine { ProductId = _plasters, Quantity = 6, UnitPrice = isSubmitted ? 1.5m : null }
            ]
        };
        _db.LocationOrders.Add(order);
        await _db.SaveChangesAsync();
        return order.Id;
    }
}

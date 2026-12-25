using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class StockSuggestionStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private const string Aoife = "rep-aoife";
    private static readonly DateTimeOffset Start = new(2026, 7, 1, 23, 30, 0, TimeSpan.Zero);

    private readonly Dictionary<string, Guid> _products = [];
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private StockSuggestionStore _store = null!;
    private int _shop;
    private int _otherShop;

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

        var reps = new RepStore(_db);
        await reps.SaveAsync(new StaffMember(Aoife, Aoife, null));
        var coverage = new CoverageStore(_db, geography, reps, TimeProvider.System);
        Assert.Equal(AssignStatus.Assigned, await coverage.AssignAsync(
            new PlaceKey(CoverageLevel.Town, town),
            new StaffMember(Colm, Colm, null),
            "manager",
            [new ExpectedMove(null, 2)]));
        _store = new StockSuggestionStore(_db, coverage, new RepProductStore(_db, TimeProvider.System));

        var catalog = new CatalogStore(_db, TimeProvider.System);
        foreach (string name in new[] { "Aspirin", "Bandage", "Cream", "Drops", "Eyewash" })
            _products[name] = (await catalog.TryAddAsync(name.ToUpperInvariant(), name, 1m)).Item!.Id;
        _db.ChangeTracker.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_MergeTheLastStockCheckWithRecentOrders_When_BothHaveProducts()
    {
        // Another rep's check counts, because the list belongs to the location.
        await AddCallAsync(0, ("Eyewash", 9));
        await AddCallAsync(1, Aoife, CallChannel.InPerson, _shop, ("Bandage", 4), ("Aspirin", null));
        await AddOrderAsync(2, LocationOrderState.Accepted, "Cream", "Bandage");
        await AddOrderAsync(3, LocationOrderState.Accepted, "Cream");

        SuggestedStock suggested = (await _store.ReadAsync(_shop, Colm))!;

        Assert.Equal(
            [("Aspirin", true, null, false), ("Bandage", true, 4, true), ("Cream", false, null, true)],
            suggested.Items.Select(item => (item.Name, item.WasOnLastCheck, item.LastCount, item.IsOnRecentOrder)));

        // Half past midnight in Ireland, on the day after it was in UTC.
        Assert.Equal(new DateTime(2026, 7, 3, 0, 30, 0), suggested.LastCheckedAt?.DateTime);
    }

    [Fact]
    public async Task Should_UseOnlyThreeAcceptedOrdersAndTheLastInPersonStock_When_ThereIsMore()
    {
        await AddCallAsync(0, ("Aspirin", 1));
        await AddCallAsync(5, Colm, CallChannel.Phone, _shop, ("Eyewash", 2));
        await AddCallAsync(6);
        await AddCallAsync(7, Colm, CallChannel.InPerson, _otherShop, ("Eyewash", 2));
        await AddOrderAsync(1, LocationOrderState.Accepted, "Eyewash");
        await AddOrderAsync(2, LocationOrderState.Accepted, "Bandage");
        await AddOrderAsync(3, LocationOrderState.Accepted, "Cream");
        await AddOrderAsync(4, LocationOrderState.Accepted, "Drops");
        await AddOrderAsync(5, LocationOrderState.Draft, "Eyewash");
        await AddOrderAsync(6, LocationOrderState.Pending, "Eyewash");

        Assert.Equal(["Aspirin", "Bandage", "Cream", "Drops"], await ReadNamesAsync());
    }

    [Fact]
    public async Task Should_LeaveOutARestrictedProduct_When_TheRepHasNoPermission()
    {
        await AddCallAsync(0, ("Aspirin", 1), ("Bandage", 2));
        await AddOrderAsync(1, LocationOrderState.Accepted, "Bandage");
        var group = new RestrictionGroup { Name = "Pharmacy", NormalizedName = "PHARMACY" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await new ProductStore(_db, TimeProvider.System).SetRestrictionGroupAsync(_products["Bandage"], group.Id);
        Assert.Equal(["Aspirin"], await ReadNamesAsync());

        await new RestrictionPermissionStore(_db).GrantAsync(Colm, group.Id);
        Assert.Equal(["Aspirin", "Bandage"], await ReadNamesAsync());
    }

    [Fact]
    public async Task Should_KeepEveryCheckedProduct_When_OrdersWouldOverfillTheCall()
    {
        CatalogItem[] many =
        [
            .. Enumerable.Range(0, CallLimits.MaxProducts)
                .Select(i => CatalogItem.Create(Guid.NewGuid(), $"A-{i:D3}", $"A {i:D3}", 1m))
        ];
        _db.CatalogItems.AddRange(many);
        await _db.SaveChangesAsync();
        foreach (CatalogItem item in many)
            _products[item.Name] = item.Id;
        await AddCallAsync(0, ("Eyewash", 1));
        await AddOrderAsync(1, LocationOrderState.Accepted, [.. many.Select(item => item.Name)]);

        IReadOnlyList<string> names = await ReadNamesAsync();

        Assert.Equal(CallLimits.MaxProducts, names.Count);
        Assert.Equal("Eyewash", names[^1]);
    }

    [Fact]
    public async Task Should_SuggestNothing_When_TheLocationHasNoHistoryOrIsNotTheReps()
    {
        SuggestedStock suggested = (await _store.ReadAsync(_shop, Colm))!;
        Assert.Null(suggested.LastCheckedAt);
        Assert.Empty(suggested.Items);

        await AddCallAsync(0, Aoife, CallChannel.InPerson, _shop, ("Aspirin", 1));
        Assert.Null(await _store.ReadAsync(_shop, Aoife));
        Assert.Null(await _store.ReadAsync(-1, Colm));
    }

    [Fact]
    public async Task Should_AddToTheLastStockCheck_When_AFollowUpCountsMore()
    {
        int check = await AddCallAsync(0, ("Aspirin", 1), ("Bandage", null), ("Cream", 3));
        await AddFollowUpAsync(1, check, CallChannel.InPerson, ("Bandage", 7), ("Aspirin", null), ("Drops", 2));
        await AddFollowUpAsync(2, check, CallChannel.Phone, ("Cream", 0));

        SuggestedStock suggested = (await _store.ReadAsync(_shop, Colm))!;

        // The phone count is newer, but only the visit was a stock check.
        Assert.Equal(
            [("Aspirin", 1), ("Bandage", 7), ("Cream", 0), ("Drops", 2)],
            suggested.Items.Select(item => (item.Name, item.LastCount)));
        Assert.Equal(new DateTime(2026, 7, 3, 0, 30, 0), suggested.LastCheckedAt?.DateTime);

        // The calls themselves keep what they said.
        Assert.Equal(3, (await _db.CallStockLines.AsNoTracking()
            .SingleAsync(line => line.CallId == check && line.ProductId == _products["Cream"])).Count);
    }

    [Fact]
    public async Task Should_UseTheLatestCount_When_TheFollowUpAddsToAnOlderCall()
    {
        int old = await AddCallAsync(0, ("Aspirin", 1), ("Eyewash", 1));
        await AddFollowUpAsync(1, old, CallChannel.InPerson, ("Eyewash", 5));
        await AddCallAsync(2, ("Aspirin", 2), ("Bandage", 4));
        await AddFollowUpAsync(3, old, CallChannel.InPerson, ("Aspirin", 9));
        int phone = await AddCallAsync(4, Colm, CallChannel.Phone, _shop, ("Cream", 1));
        await AddFollowUpAsync(5, phone, CallChannel.Phone, ("Drops", 1));

        Assert.Equal(
            [("Aspirin", 9), ("Bandage", 4)],
            (await _store.ReadAsync(_shop, Colm))!.Items.Select(item => (item.Name, item.LastCount)));
    }

    [Fact]
    public async Task Should_StartTheFollowUpWithWhatIsStillNotChecked_When_TheRepOwnsTheLocation()
    {
        int check = await AddCallAsync(
            0, Aoife, CallChannel.InPerson, _shop, ("Eyewash", null), ("Drops", null), ("Cream", null), ("Aspirin", 1));
        int followUp = await AddFollowUpAsync(1, check, CallChannel.Phone, ("Drops", 2));

        foreach (int call in new[] { check, followUp })
        {
            FollowUpStart start = (await _store.ReadFollowUpAsync(_shop, Colm, call))!;
            Assert.Equal((check, CallChannel.InPerson, Aoife), (start.Original.Id, start.Original.Channel, start.Original.RepName));
            Assert.Equal(["Cream", "Eyewash"], start.NotChecked.Select(product => product.Name));
        }

        Assert.Null(await _store.ReadFollowUpAsync(_otherShop, Colm, check));
        Assert.Null(await _store.ReadFollowUpAsync(_shop, Aoife, check));
        Assert.Null(await _store.ReadFollowUpAsync(_shop, Colm, -1));
    }

    private async Task<IReadOnlyList<string>> ReadNamesAsync() =>
        [.. (await _store.ReadAsync(_shop, Colm))!.Items.Select(item => item.Name)];

    private Task<int> AddCallAsync(int day, params (string Product, int? Count)[] lines) =>
        AddCallAsync(day, Colm, CallChannel.InPerson, _shop, lines);

    private Task<int> AddCallAsync(
        int day, string rep, CallChannel channel, int location, params (string Product, int? Count)[] lines) =>
        AddCallAsync(day, rep, channel, location, null, lines);

    private Task<int> AddFollowUpAsync(
        int day, int original, CallChannel channel, params (string Product, int? Count)[] lines) =>
        AddCallAsync(day, Colm, channel, _shop, original, lines);

    private async Task<int> AddCallAsync(
        int day, string rep, CallChannel channel, int location, int? followUpOf, (string Product, int? Count)[] lines)
    {
        var call = new Call
        {
            SubmissionId = Guid.NewGuid(),
            LocationId = location,
            RepId = rep,
            Channel = channel,
            CapturedAtUtc = Start.AddDays(day),
            FollowUpOfId = followUpOf,
            StockLines =
            [
                .. lines.Select(line => new CallStockLine
                {
                    ProductId = _products[line.Product], Count = line.Count, IsLow = false
                })
            ]
        };
        _db.Calls.Add(call);
        await _db.SaveChangesAsync();
        return call.Id;
    }

    private async Task AddOrderAsync(int day, LocationOrderState state, params string[] products)
    {
        _db.LocationOrders.Add(new LocationOrder
        {
            LocationId = _shop,
            RepId = Aoife,
            State = state,
            CapturedAtUtc = Start.AddDays(day),
            Lines = [.. products.Select(name => new LocationOrderLine { ProductId = _products[name], Quantity = 1 })]
        });
        await _db.SaveChangesAsync();
    }
}

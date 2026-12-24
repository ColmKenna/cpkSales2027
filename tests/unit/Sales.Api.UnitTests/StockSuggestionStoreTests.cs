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
        _store = new StockSuggestionStore(_db, coverage, new RepProductStore(_db));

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
            .. Enumerable.Range(0, CallLimits.MaxStockLines)
                .Select(i => CatalogItem.Create(Guid.NewGuid(), $"A-{i:D3}", $"A {i:D3}", 1m))
        ];
        _db.CatalogItems.AddRange(many);
        await _db.SaveChangesAsync();
        foreach (CatalogItem item in many)
            _products[item.Name] = item.Id;
        await AddCallAsync(0, ("Eyewash", 1));
        await AddOrderAsync(1, LocationOrderState.Accepted, [.. many.Select(item => item.Name)]);

        IReadOnlyList<string> names = await ReadNamesAsync();

        Assert.Equal(CallLimits.MaxStockLines, names.Count);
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

    private async Task<IReadOnlyList<string>> ReadNamesAsync() =>
        [.. (await _store.ReadAsync(_shop, Colm))!.Items.Select(item => item.Name)];

    private Task AddCallAsync(int day, params (string Product, int? Count)[] lines) =>
        AddCallAsync(day, Colm, CallChannel.InPerson, _shop, lines);

    private async Task AddCallAsync(
        int day, string rep, CallChannel channel, int location, params (string Product, int? Count)[] lines)
    {
        _db.Calls.Add(new Call
        {
            SubmissionId = Guid.NewGuid(),
            LocationId = location,
            RepId = rep,
            Channel = channel,
            CapturedAtUtc = Start.AddDays(day),
            StockLines =
            [
                .. lines.Select(line => new CallStockLine
                {
                    ProductId = _products[line.Product], Count = line.Count, IsLow = false
                })
            ]
        });
        await _db.SaveChangesAsync();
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

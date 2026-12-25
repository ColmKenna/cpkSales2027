using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class RangeArchiveStoreTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";
    private static readonly DateTimeOffset Now = new(2026, 7, 31, 12, 0, 0, TimeSpan.Zero);

    private readonly Dictionary<string, Guid> _products = [];
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private ProductRangeStore _ranges = null!;
    private RangeArchiveStore _store = null!;
    private int _shop;
    private int _otherShop;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _ranges = new ProductRangeStore(_db);
        _store = new RangeArchiveStore(_db, new FakeTimeProvider(Now));
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync("Leinster", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync("Murphy Group"))!.Id;
        _shop = (await customers.AddLocationAsync(customer, "Murphy's Pharmacy", town)).Location!.Id;
        _otherShop = (await customers.AddLocationAsync(customer, "Murphy's Annex", town)).Location!.Id;
        await new RepStore(_db).SaveAsync(new StaffMember(Colm, "Colm", null));
        var catalog = new CatalogStore(_db, TimeProvider.System);
        foreach (string name in new[] { "Aspirin", "Bandage", "Cream", "Drops" })
            _products[name] = (await catalog.TryAddAsync(name.ToUpperInvariant(), name, 1m)).Item!.Id;
        _db.ChangeTracker.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_TakeOnlyTheProductsInNoOtherActiveRangeOffSale_When_ARangeIsArchived()
    {
        int old = await CreateAsync("Summer 2025", "Bandage");
        Assert.Equal(new RangeArchiveImpact(1, 0), (await PreviewAsync(old)).Impact);
        await ArchiveAsync(old, new RangeArchiveImpact(1, 0));
        int summer = await CreateAsync("Summer 2026", "Aspirin", "Bandage", "Cream");
        await CreateAsync("Core stock", "Cream", "Drops");

        RangeArchivePreview preview = await PreviewAsync(summer);
        Assert.Equal(new RangeSummary(summer, "Summer 2026", 3), preview.Range);
        Assert.Equal(new RangeArchiveImpact(2, 1), preview.Impact);
        Assert.Equal(["Aspirin", "Bandage"], preview.Products.Select(product => product.Name));

        ArchiveRangeResult archived = await ArchiveAsync(summer, preview.Impact);
        Assert.Equal(new RangeSummary(summer, "Summer 2026", 3, true), archived.Range);
        Assert.Equal(["Cream", "Drops"], (await _db.OrderableItems().ToListAsync())
            .Select(item => item.Name).Where(_products.ContainsKey).Order());

        // It keeps its products, so that it can be copied.
        Assert.Equal(3, (await _ranges.FindAsync(summer))!.ProductCount);
    }

    [Fact]
    public async Task Should_ChangeNothing_When_TheImpactIsNotAsExpected()
    {
        int summer = await CreateAsync("Summer 2026", "Aspirin", "Bandage");
        RangeArchiveImpact seen = (await PreviewAsync(summer)).Impact;
        await CreateAsync("Core stock", "Aspirin");

        Assert.Equal(ArchiveRangeStatus.ImpactChanged, (await _store.ArchiveAsync(summer, seen)).Status);
        Assert.False((await _ranges.FindAsync(summer))!.IsArchived);

        await ArchiveAsync(summer, new RangeArchiveImpact(1, 1));
        Assert.Equal(ArchiveRangeStatus.AlreadyArchived,
            (await _store.ArchiveAsync(summer, new RangeArchiveImpact(1, 1))).Status);
        Assert.Equal(ArchiveRangeStatus.AlreadyArchived, (await _store.PreviewAsync(summer)).Status);
        Assert.Equal(ArchiveRangeStatus.NotFound, (await _store.PreviewAsync(-1)).Status);
        Assert.Equal(ArchiveRangeStatus.NotFound, (await _store.ArchiveAsync(-1, seen)).Status);
    }

    [Fact]
    public async Task Should_PutItsProductsBackOnSale_When_ARangeIsUnarchived()
    {
        int summer = await CreateAsync("Summer 2026", "Aspirin", "Bandage", "Cream");
        int core = await CreateAsync("Core stock", "Cream", "Drops");
        await _ranges.RemoveProductAsync(core, _products["Drops"], allowUnavailable: true);
        await ArchiveAsync(summer, new RangeArchiveImpact(2, 1));

        var active = new UnarchivedRange(summer, "Summer 2026", true, 2);
        Assert.Equal(new UnarchiveRangeResult(UnarchiveRangeStatus.Active, active), await _store.UnarchiveAsync(summer));

        Assert.Equal(new RangeSummary(summer, "Summer 2026", 3), await _ranges.FindAsync(summer));
        Assert.Equal(["Aspirin", "Bandage", "Cream"], (await _db.OrderableItems().ToListAsync())
            .Select(item => item.Name).Where(_products.ContainsKey).Order());

        // Repeating it changes nothing.
        Assert.Equal(active with { WasArchived = false, BackOnSale = 0 }, (await _store.UnarchiveAsync(summer)).Range);
        Assert.Equal(UnarchiveRangeStatus.NotFound, (await _store.UnarchiveAsync(-1)).Status);
    }

    [Fact]
    public async Task Should_KeepRetiredProductsUnavailable_When_TheirRangeIsUnarchived()
    {
        int summer = await CreateAsync("Summer 2026", "Aspirin", "Bandage", "Cream", "Drops");
        await CreateAsync("Core stock", "Cream", "Drops");
        var retirement = new ProductRetirementStore(_db, new FakeTimeProvider(Now));
        await retirement.RetireAsync(_products["Bandage"]);
        await retirement.RetireAsync(_products["Cream"]);

        RangeArchivePreview preview = await PreviewAsync(summer);
        Assert.Equal(new RangeArchiveImpact(1, 1), preview.Impact);
        Assert.Equal("Aspirin", Assert.Single(preview.Products).Name);
        await ArchiveAsync(summer, preview.Impact);

        Assert.Equal(1, (await _store.UnarchiveAsync(summer)).Range!.BackOnSale);
        Assert.Equal(["Aspirin", "Drops"], (await _db.OrderableItems().ToListAsync())
            .Select(item => item.Name).Where(_products.ContainsKey).Order());
    }

    [Fact]
    public async Task Should_CountWhoIsAffected_When_PreviewingARetirement()
    {
        await AddCallAsync(-9, _shop, ("Aspirin", 5));
        await AddCallAsync(-9, _otherShop, ("Aspirin", 5));
        await AddCallAsync(-8, _otherShop, ("Aspirin", 0));
        await AddOrderAsync(LocationOrderState.Accepted, -29, "Aspirin");
        await AddOrderAsync(LocationOrderState.Accepted, -31, "Aspirin");
        await AddOrderAsync(LocationOrderState.Draft, 0, "Aspirin");
        await AddOrderAsync(LocationOrderState.Pending, 0, "Aspirin", "Drops");
        await AddOrderAsync(LocationOrderState.Pending, 0, "Drops");

        ProductRetirementPreview preview = (await new ProductRetirementStore(_db, new FakeTimeProvider(Now))
            .PreviewAsync(_products["Aspirin"])).Preview!;

        Assert.Equal(
            new UnavailableProduct(
                _products["Aspirin"], "ASPIRIN", "Aspirin", Locations: 1, RecentOrders: 1, OpenOrders: 2),
            preview.Product);
        Assert.Empty(preview.Ranges);
    }

    [Fact]
    public async Task Should_StayArchived_When_AnotherActiveRangeHasItsName()
    {
        int first = await CreateAsync("Summer 2026", "Aspirin");
        await ArchiveAsync(first, new RangeArchiveImpact(1, 0));
        int second = await CreateAsync("SUMMER 2026", "Bandage");

        Assert.Equal(new UnarchiveRangeResult(UnarchiveRangeStatus.DuplicateName), await _store.UnarchiveAsync(first));
        Assert.True((await _ranges.FindAsync(first))!.IsArchived);

        // The name is free again once that one is archived too.
        await ArchiveAsync(second, new RangeArchiveImpact(1, 0));
        Assert.Equal(UnarchiveRangeStatus.Active, (await _store.UnarchiveAsync(first)).Status);
    }

    [Fact]
    public async Task Should_RankProductsByLocationsThenRecentOrders_When_ShowingTheImpact()
    {
        int summer = await CreateAsync("Summer 2026", "Aspirin", "Bandage", "Cream", "Drops");
        await AddCallAsync(-60, _shop, ("Drops", 2));
        await AddCallAsync(-60, _otherShop, ("Drops", 1), ("Bandage", 1));
        await AddOrderAsync(LocationOrderState.Accepted, -29, "Cream");
        await AddOrderAsync(LocationOrderState.Accepted, -1, "Cream", "Bandage");
        await AddOrderAsync(LocationOrderState.Accepted, -31, "Aspirin");
        await AddOrderAsync(LocationOrderState.Cancelled, -1, "Aspirin");

        Assert.Equal(
            [("Drops", 2, 0), ("Bandage", 1, 1), ("Cream", 0, 2), ("Aspirin", 0, 0)],
            (await PreviewAsync(summer)).Products.Select(product => (product.Name, product.Locations, product.RecentOrders)));
    }

    [Fact]
    public async Task Should_CountEachOpenOrderOnce_When_ItHasAProductThatBecomesUnavailable()
    {
        int summer = await CreateAsync("Summer 2026", "Aspirin", "Bandage", "Cream");
        await CreateAsync("Core stock", "Cream");
        await AddOrderAsync(LocationOrderState.Draft, 0, "Aspirin", "Bandage");
        await AddOrderAsync(LocationOrderState.Pending, 0, "Aspirin", "Cream");
        await AddOrderAsync(LocationOrderState.Pending, 0, "Cream");
        await AddOrderAsync(LocationOrderState.Accepted, 0, "Aspirin");
        await AddOrderAsync(LocationOrderState.Cancelled, 0, "Aspirin");

        RangeArchivePreview preview = await PreviewAsync(summer);

        Assert.Equal(2, preview.OpenOrders);
        Assert.Equal([("Aspirin", 2), ("Bandage", 1)],
            preview.Products.Select(product => (product.Name, product.OpenOrders)));
    }

    [Fact]
    public async Task Should_UseTheLatestCountAtEachLocation_When_CountingWhoStocksAProduct()
    {
        int summer = await CreateAsync("Summer 2026", "Aspirin", "Bandage", "Cream", "Drops");
        int check = await AddCallAsync(-9, _shop, ("Aspirin", 5), ("Bandage", 5), ("Cream", 0));
        await AddCallAsync(-8, _shop, ("Aspirin", 0), ("Bandage", null));

        // A phone call counts only when it adds to a visit.
        await AddCallAsync(-7, _shop, CallChannel.Phone, check, ("Cream", 3));
        int phone = await AddCallAsync(-6, _shop, CallChannel.Phone, null, ("Aspirin", 4), ("Bandage", 0), ("Drops", 1));
        Assert.Equal(["Bandage", "Cream"], await ReadStockedAsync());

        // A visit that adds to a phone call is a stock check itself.
        await AddCallAsync(-5, _shop, CallChannel.InPerson, phone, ("Drops", 1));
        Assert.Equal(["Bandage", "Cream", "Drops"], await ReadStockedAsync());

        async Task<IEnumerable<string>> ReadStockedAsync() => (await PreviewAsync(summer)).Products
            .Where(product => product.Locations == 1).Select(product => product.Name);
    }

    private async Task<int> CreateAsync(string name, params string[] products) =>
        (await _ranges.CreateAsync(name, products.Select(product => _products[product]).ToHashSet())).Range!.Id;

    private async Task<RangeArchivePreview> PreviewAsync(int range) => (await _store.PreviewAsync(range)).Preview!;

    private async Task<ArchiveRangeResult> ArchiveAsync(int range, RangeArchiveImpact expected)
    {
        ArchiveRangeResult result = await _store.ArchiveAsync(range, expected);
        Assert.Equal(ArchiveRangeStatus.Archived, result.Status);
        return result;
    }

    private Task<int> AddCallAsync(int day, int location, params (string Product, int? Count)[] lines) =>
        AddCallAsync(day, location, CallChannel.InPerson, null, lines);

    private async Task<int> AddCallAsync(
        int day, int location, CallChannel channel, int? followUpOf, params (string Product, int? Count)[] lines)
    {
        var call = new Call
        {
            SubmissionId = Guid.NewGuid(),
            LocationId = location,
            RepId = Colm,
            Channel = channel,
            CapturedAtUtc = Now.AddDays(day),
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

    private async Task AddOrderAsync(LocationOrderState state, int day, params string[] products)
    {
        _db.LocationOrders.Add(new LocationOrder
        {
            LocationId = _shop,
            RepId = Colm,
            State = state,
            CapturedAtUtc = Now.AddDays(day),
            AcceptedAtUtc = state == LocationOrderState.Accepted ? Now.AddDays(day) : null,
            Lines = [.. products.Select(name => new LocationOrderLine { ProductId = _products[name], Quantity = 1 })]
        });
        await _db.SaveChangesAsync();
    }
}

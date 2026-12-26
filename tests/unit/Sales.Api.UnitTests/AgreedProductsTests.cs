using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.UnitTests;

public sealed class AgreedProductsTests : IAsyncLifetime
{
    private const string Colm = "rep-colm";

    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private RepProductStore _products = null!;
    private int _master;
    private int _branch;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _products = new RepProductStore(_db, TimeProvider.System);
        await _db.CatalogItems.ExecuteDeleteAsync();
        await new RepStore(_db).SaveAsync(new StaffMember(Colm, "Colm", null));
        (_master, _branch) = await AddChainAsync("Murphy");
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_ListEachProductOnceInTheOldestRange_When_ABranchHasSeveralAgreedRanges()
    {
        Guid balm = await AddAsync("Balm"), gift = await AddAsync("Gift"), spray = await AddAsync("Spray");
        await AddAsync("Tape");
        await AgreeAsync("Christmas 2026", 9, balm, gift);
        await AgreeAsync("Everyday", 1, spray, balm);
        await AgreeAsync("Repeats", 10, balm);

        // Another chain's ranges don't count here.
        (int otherMaster, _) = await AddChainAsync("Hickey");
        await AgreeAsync("Hickey", 2, otherMaster, gift);

        Assert.Equal(
            ["Everyday: Balm, Spray", "Christmas 2026: Gift", "Repeats: ", "Others: Tape"], await ReadAsync(_branch));
        Assert.Equal(
            ["Everyday: Balm, Spray", "Christmas 2026: Gift", "Repeats: ", "Others: Tape"], await ReadAsync(_master));
        Assert.Equal(["Others: Balm, Gift, Spray, Tape"], Describe(await _products.SearchAsync(Colm, null, locationId: _branch)));

        // Without branches there is no chain, whatever was agreed before.
        await _db.Locations.Where(l => l.Id == _branch)
            .ExecuteUpdateAsync(l => l.SetProperty(location => location.MasterLocationId, (int?)null));
        Assert.Equal(["Others: Balm, Gift, Spray, Tape"], await ReadAsync(_master));
        Assert.Equal(["Others: Balm, Gift, Spray, Tape"], await ReadAsync(_branch));
    }

    [Fact]
    public async Task Should_LeaveOutRangesAndProducts_When_TheyAreArchivedOrRestricted()
    {
        Guid balm = await AddAsync("Balm"), tablets = await AddAsync("Tablets");
        var group = new RestrictionGroup { Name = "Medicines", NormalizedName = "MEDICINES" };
        _db.RestrictionGroups.Add(group);
        await _db.SaveChangesAsync();
        await _db.CatalogItems.Where(item => item.Id == tablets)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, group.Id));
        await AgreeAsync("Medicines", 1, tablets);
        int summer = await AgreeAsync("Summer", 2, balm, tablets);
        await AgreeAsync("Everyday", 3, balm);

        Assert.Equal(["Summer: Balm", "Everyday: ", "Others: "], await ReadAsync(_branch));

        // A product of an archived range moves on to the next one that has it.
        await _db.ProductRanges.Where(range => range.Id == summer)
            .ExecuteUpdateAsync(range => range.SetProperty(r => r.IsArchived, true));
        Assert.Equal(["Everyday: Balm", "Others: "], await ReadAsync(_branch));

        await new RestrictionPermissionStore(_db).GrantAsync(Colm, group.Id);
        Assert.Equal(["Medicines: Tablets", "Everyday: Balm", "Others: "], await ReadAsync(_branch));
    }

    [Fact]
    public async Task Should_NarrowAndPageEveryList_When_TheRepSearches()
    {
        List<Guid> balms = [];
        for (int i = 0; i <= RepProductStore.PageLimit; i++)
            balms.Add(await AddAsync($"Balm {i:00}"));
        Guid spray = await AddAsync("Spray");
        await AddAsync("Balm loose");
        int everyday = await AgreeAsync("Everyday", 1, [.. balms, spray]);

        RepProductMatches first = await SearchAsync("balm", null, null);
        AgreedProducts section = Assert.Single(first.Agreed);
        Assert.Equal(RepProductStore.PageLimit, section.Items.Count);
        Assert.NotNull(section.Next);
        Assert.Equal("Balm loose", Assert.Single(first.Items).Name);
        Assert.Null(first.Next);

        AgreedProducts second = Assert.Single((await SearchAsync("balm", null, section.Next)).Agreed);
        Assert.Equal(balms, section.Items.Concat(second.Items).Select(item => item.Id));
        Assert.Null(second.Next);

        RepProductMatches filteredFirst = await SearchAsync(null, everyday, null);
        AgreedProducts filteredPage1 = Assert.Single(filteredFirst.Agreed);
        Assert.Equal(RepProductStore.PageLimit, filteredPage1.Items.Count);
        Assert.NotNull(filteredPage1.Next);
        Assert.Empty(filteredFirst.Items);

        RepProductMatches filteredSecond = await SearchAsync(null, everyday, filteredPage1.Next);
        AgreedProducts filteredPage2 = Assert.Single(filteredSecond.Agreed);
        Assert.Equal(balms.Count + 1, filteredPage1.Items.Count + filteredPage2.Items.Count);
        Assert.Null(filteredPage2.Next);
        Assert.Empty(filteredSecond.Items);

        Task<RepProductMatches> SearchAsync(string? search, int? range, string? cursor) => _products.SearchAsync(
            Colm, search, rangeId: range, cursor: cursor, locationId: _branch, separateAgreed: true);
    }

    private async Task<string[]> ReadAsync(int location) =>
        Describe(await _products.SearchAsync(Colm, null, locationId: location, separateAgreed: true));

    private static string[] Describe(RepProductMatches found) =>
    [
        .. found.Agreed.Select(range => $"{range.Name}: {Names(range.Items)}"), $"Others: {Names(found.Items)}"
    ];

    private static string Names(IEnumerable<RepProduct> items) => string.Join(", ", items.Select(item => item.Name));

    private async Task<Guid> AddAsync(string name) =>
        (await new CatalogStore(_db, TimeProvider.System).TryAddAsync(name.ToUpperInvariant(), name, 2m)).Item!.Id;

    private Task<int> AgreeAsync(string name, int month, params Guid[] products) =>
        AgreeAsync(name, month, _master, products);

    private async Task<int> AgreeAsync(string name, int month, int master, params Guid[] products)
    {
        var range = new ProductRange
        {
            Name = name,
            NormalizedName = name.ToUpperInvariant(),
            Products = [.. products.Select(product => new RangeProduct { ProductId = product })]
        };
        _db.AgreedRanges.Add(new AgreedRange
        {
            MasterLocationId = master,
            RangeId = 0,
            Range = range,
            AgreedAtUtc = new DateTimeOffset(2026, month, 1, 9, 0, 0, TimeSpan.Zero)
        });
        await _db.SaveChangesAsync();
        return range.Id;
    }

    private async Task<(int Master, int Branch)> AddChainAsync(string name)
    {
        var geography = new GeographyStore(_db);
        int region = (await geography.AddAsync($"{name} region", null, null)).Place!.Id;
        int county = (await geography.AddAsync("Wicklow", region, null)).Place!.Id;
        int town = (await geography.AddAsync("Rathdrum", region, county)).Place!.Id;
        var customers = new CustomerStore(_db);
        int customer = (await customers.AddAsync(name))!.Id;
        int master = (await customers.AddLocationAsync(customer, "Head office", town)).Location!.Id;
        int branch = (await customers.AddLocationAsync(customer, "Branch", town)).Location!.Id;
        Assert.Equal(SetLocationSetupStatus.Saved, await new LocationSetupStore(_db).SetAsync(
            customer, branch, new LocationSetup(null, [], master), new LocationSetup(null, [], null)));
        return (master, branch);
    }
}

using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.UnitTests;

public sealed class ProductSearchStoreTests : IAsyncLifetime
{
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CatalogStore _catalog = null!;
    private CategoryStore _categories = null!;
    private ProductListStore _lists = null!;
    private ProductSearchStore _products = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _catalog = new CatalogStore(_db, TimeProvider.System);
        _categories = new CategoryStore(_db);
        _lists = new ProductListStore(_db);
        _products = new ProductSearchStore(_db);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_FindOnlyWhatMatchesEveryPart_When_PartsAreCombined()
    {
        int skincare = await AddCategoryAsync("Skincare"), suncare = await AddCategoryAsync("Suncare", skincare);
        int haircare = await AddCategoryAsync("Haircare");
        int sunCo = await AddEntryAsync(ProductListKind.Brands, "SunCo"), oldCo = await AddEntryAsync(ProductListKind.Brands, "OldCo");
        int uniphar = await AddEntryAsync(ProductListKind.Suppliers, "Uniphar");
        await AddProductAsync("SUN-200", "SPF30 Sun Lotion", suncare, sunCo, uniphar);
        await AddProductAsync("SUN-300", "After Sun Lotion", skincare, oldCo, supplier: null, alternativeBrand: sunCo);
        await AddProductAsync("HAIR-1", "Sun Shampoo", haircare, sunCo, uniphar);

        Assert.Equal(["SUN-200", "SUN-300"], await FindAsync(new ProductSearch("lotion sun-")));
        Assert.Equal(["HAIR-1", "SUN-200", "SUN-300"], await FindAsync(new ProductSearch(BrandId: sunCo)));
        Assert.Equal(["SUN-300"], await FindAsync(new ProductSearch(BrandId: oldCo)));
        Assert.Equal(["HAIR-1", "SUN-200"], await FindAsync(new ProductSearch(SupplierId: uniphar)));
        Assert.Equal(["SUN-200", "SUN-300"], await FindAsync(new ProductSearch(CategoryId: skincare)));
        Assert.Equal(["SUN-200"], await FindAsync(new ProductSearch(CategoryId: suncare)));
        Assert.Equal(["SUN-200"], await FindAsync(new ProductSearch("sun", sunCo, uniphar, skincare)));
        Assert.Empty(await FindAsync(new ProductSearch("shampoo", CategoryId: skincare)));
        Assert.Empty(await FindAsync(new ProductSearch(CategoryId: 999999)));
    }

    [Fact]
    public async Task Should_DescribeEachProduct_When_ItIsFound()
    {
        int skincare = await AddCategoryAsync("Skincare"), suncare = await AddCategoryAsync("Suncare", skincare);
        int sunCo = await AddEntryAsync(ProductListKind.Brands, "SunCo");
        await AddProductAsync("SUN-200", "SPF30", suncare, sunCo, supplier: null);
        await AddProductAsync("SUN-300", "SPF50", category: null, brand: null, supplier: null);

        ProductMatches found = await SearchAsync(new ProductSearch("SUN-"));

        Assert.Equal(2, found.Matching);
        Assert.Equal(["Skincare", "Suncare"], found.Items[0].CategoryPath);
        Assert.Equal("SunCo", found.Items[0].PrimaryBrand);
        Assert.Equal(12m, found.Items[0].Item.UnitPrice);
        Assert.Equal(ProductAvailability.Active, found.Items[0].Availability);
        Assert.Empty(found.Items[1].CategoryPath);
        Assert.Null(found.Items[1].PrimaryBrand);
    }

    [Fact]
    public async Task Should_LeaveOutArchivedCategories_Until_TheyAreAskedFor()
    {
        int active = await AddCategoryAsync("Active"), old = await AddCategoryAsync("Old");
        await AddProductAsync("SUN-200", "SPF30", active, brand: null, supplier: null);
        await AddProductAsync("SUN-300", "SPF50", old, brand: null, supplier: null);
        await AddProductAsync("SUN-400", "SPF60", category: null, brand: null, supplier: null);

        // Archiving moves the products out, so this puts one where only a direct change can.
        await _db.Categories.Where(c => c.Id == old).ExecuteUpdateAsync(c => c.SetProperty(x => x.IsArchived, true));

        Assert.Equal(["SUN-200", "SUN-400"], await FindAsync(new ProductSearch("SUN-")));
        Assert.Equal(
            ["SUN-200", "SUN-300", "SUN-400"], await FindAsync(new ProductSearch("SUN-", IncludeUnavailable: true)));
    }

    [Fact]
    public async Task Should_ListEachMatchOnceAndCountAll_When_FollowingPages()
    {
        int total = ProductSearchStore.PageLimit + 1;
        for (int i = 0; i < total; i++)
            await AddProductAsync($"PAGE-{i:000}", "Paged", category: null, brand: null, supplier: null);
        var search = new ProductSearch("paged");

        ProductMatches first = await SearchAsync(search), last = await SearchAsync(search, first.Next);

        Assert.Equal((total, total), (first.Matching, last.Matching));
        Assert.Equal($"PAGE-{total - 2:000}", first.Next);
        Assert.Equal($"PAGE-{total - 1:000}", Assert.Single(last.Items).Item.Sku);
        Assert.Null(last.Next);
    }

    private async Task<ProductMatches> SearchAsync(ProductSearch search, string? after = null) =>
        await _products.SearchAsync(search, after, await _categories.LoadTreeAsync(CancellationToken.None));

    private async Task<string[]> FindAsync(ProductSearch search)
    {
        ProductMatches found = await SearchAsync(search);
        Assert.Equal(found.Items.Count, found.Matching);
        return [.. found.Items.Select(match => match.Item.Sku)];
    }

    private async Task<int> AddCategoryAsync(string name, int? parent = null) =>
        (await _categories.AddAsync(name, parent)).Category!.Id;

    private async Task<int> AddEntryAsync(ProductListKind kind, string name) => (await _lists.AddAsync(kind, name))!.Id;

    private async Task AddProductAsync(
        string sku, string name, int? category, int? brand, int? supplier, int? alternativeBrand = null)
    {
        Guid id = (await _catalog.TryAddAsync(sku, name, 12m, category)).Item!.Id;
        int[] alternatives = alternativeBrand is { } other ? [other] : [];
        Assert.Equal(SetClassificationStatus.Set, await new ProductClassificationStore(_db).SetAsync(
            id, new ProductClassification(null, [], brand, alternatives, supplier)));
    }
}

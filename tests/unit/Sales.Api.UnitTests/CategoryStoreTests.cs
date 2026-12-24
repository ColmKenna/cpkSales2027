using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features;
using Sales.Api.Features.Catalog;

namespace Sales.Api.UnitTests;

public sealed class CategoryStoreTests : IAsyncLifetime
{
    private OrderingTestDatabase _database = null!;
    private OrderingDbContext _db = null!;
    private CategoryStore _store = null!;

    public async ValueTask InitializeAsync()
    {
        _database = await OrderingTestDatabase.CreateAsync();
        _db = _database.CreateContext();
        _store = new CategoryStore(_db);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Should_CountProductsHereAndAtEveryLevelBeneath_When_OpeningACategory()
    {
        CategoryLink health = await AddAsync("Health");
        CategoryLink skincare = await AddAsync("Skincare", health);
        CategoryLink suncare = await AddAsync("Suncare", skincare);
        CategoryLink kids = await AddAsync("Kids", suncare);
        CategoryLink cleansers = await AddAsync("Cleansers", skincare);
        CategoryLink haircare = await AddAsync("Haircare", health);
        await AddProductsAsync(skincare, "SKIN", 2);
        await AddProductsAsync(suncare, "SUN", 3);
        await AddProductsAsync(kids, "KIDS", 4);
        await AddProductsAsync(haircare, "HAIR", 5);

        CategoryPage page = (await _store.FindAsync(skincare.Id, null))!;
        CategoryPage top = (await _store.FindAsync(null, null))!;

        Assert.Equal((9, 2), (page.ProductsBeneath, page.ProductsHere));
        Assert.Equal([health, skincare], page.Path);
        Assert.Equal(
            [new SubcategorySummary(cleansers.Id, "Cleansers", 0), new SubcategorySummary(suncare.Id, "Suncare", 7)],
            page.Subcategories);
        Assert.Equal(["SKIN-01", "SKIN-02"], page.Products.Select(product => product.Sku));
        Assert.Null(page.Next);

        // The three sample items have no category, so they are not counted anywhere in the tree.
        Assert.Equal((14, 0), (top.ProductsBeneath, top.ProductsHere));
        Assert.Empty(top.Path);
        Assert.Empty(top.Products);
        Assert.Equal([new SubcategorySummary(health.Id, "Health", 14)], top.Subcategories);
    }

    [Fact]
    public async Task Should_KeepTheWholePathAndCount_When_TheTreeIsEightLevelsDeep()
    {
        List<CategoryLink> path = [];
        for (int level = 1; level <= 8; level++)
            path.Add(await AddAsync($"Level {level}", path.LastOrDefault()));
        await AddProductsAsync(path[^1], "DEEP", 1);

        Assert.Equal(path, (await _store.FindAsync(path[^1].Id, null))!.Path);
        Assert.Equal(1, (await _store.FindAsync(path[0].Id, null))!.ProductsBeneath);
    }

    [Fact]
    public async Task Should_ReturnFullPathsInTreeOrder_When_SearchFindsNamesInSeveralBranches()
    {
        CategoryLink health = await AddAsync("Health");
        CategoryLink haircare = await AddAsync("Haircare", health);
        CategoryLink hairAccessories = await AddAsync("Accessories", haircare);
        CategoryLink beauty = await AddAsync("Beauty");
        CategoryLink nails = await AddAsync("Nails", beauty);
        CategoryLink nailAccessories = await AddAsync("Accessories", nails);
        CategoryLink travel = await AddAsync("Travel accessories");

        CategoryMatches matches = await _store.SearchAsync("accessories");

        Assert.Equal(
            [
                (nailAccessories.Id, "Beauty > Nails > Accessories"),
                (hairAccessories.Id, "Health > Haircare > Accessories"),
                (travel.Id, "Travel accessories")
            ],
            matches.Items.Select(match => (match.Id, string.Join(" > ", match.Path))));
        Assert.False(matches.HasMore);
        Assert.Empty((await _store.SearchAsync("%")).Items);
    }

    [Fact]
    public async Task Should_SayThereAreMore_When_SearchFindsMoreThanOnePage()
    {
        for (int i = 0; i <= CursorPagination.DefaultPageLimit; i++)
            await AddAsync($"Shade {i:D2}");

        CategoryMatches matches = await _store.SearchAsync("shade");

        Assert.Equal(CursorPagination.DefaultPageLimit, matches.Items.Count);
        Assert.True(matches.HasMore);
    }

    [Fact]
    public async Task Should_ListEveryProductOnce_When_FollowingPages()
    {
        CategoryLink category = await AddAsync("Suncare");
        await AddProductsAsync(category, "SUN", CursorPagination.DefaultPageLimit + 1);

        CategoryPage first = (await _store.FindAsync(category.Id, null))!;
        CategoryPage second = (await _store.FindAsync(category.Id, first.Next))!;

        Assert.Equal(CursorPagination.DefaultPageLimit, first.Products.Count);
        Assert.Equal(
            Enumerable.Range(1, CursorPagination.DefaultPageLimit + 1).Select(i => $"SUN-{i:D2}"),
            first.Products.Concat(second.Products).Select(product => product.Sku));
        Assert.Equal(first.ProductsHere, second.ProductsHere);
        Assert.Null(second.Next);
    }

    [Fact]
    public async Task Should_RefuseNameOnlyUnderTheSameParent_When_CaseDiffers()
    {
        CategoryLink health = await AddAsync("Health");
        CategoryLink beauty = await AddAsync("Beauty");
        await AddAsync("Accessories", health);

        AddCategoryResult duplicateTop = await _store.AddAsync("HEALTH", null);
        AddCategoryResult duplicateChild = await _store.AddAsync("ACCESSORIES", health.Id);
        AddCategoryResult otherParent = await _store.AddAsync("Accessories", beauty.Id);
        AddCategoryResult sameAsParent = await _store.AddAsync("Health", health.Id);

        Assert.Equal(new AddCategoryResult(AddCategoryStatus.DuplicateName), duplicateTop);
        Assert.Equal(new AddCategoryResult(AddCategoryStatus.DuplicateName), duplicateChild);
        Assert.Equal(AddCategoryStatus.Added, otherParent.Status);
        Assert.Equal(AddCategoryStatus.Added, sameAsParent.Status);
    }

    [Fact]
    public async Task Should_FindAndSaveNothing_When_CategoryDoesNotExist()
    {
        Assert.Null(await _store.FindAsync(999, null));
        Assert.Equal(AddCategoryStatus.ParentNotFound, (await _store.AddAsync("Suncare", 999)).Status);
        Assert.Equal(0, await _db.Categories.CountAsync());
    }

    private async Task<CategoryLink> AddAsync(string name, CategoryLink? parent = null)
    {
        AddCategoryResult result = await _store.AddAsync(name, parent?.Id);
        Assert.Equal(AddCategoryStatus.Added, result.Status);
        return result.Category!;
    }

    private async Task AddProductsAsync(CategoryLink category, string prefix, int count)
    {
        await using OrderingDbContext db = _database.CreateContext();
        db.CatalogItems.AddRange(Enumerable.Range(1, count).Reverse().Select(index => new CatalogItem
        {
            Id = Guid.CreateVersion7(),
            Sku = $"{prefix}-{index:D2}",
            Name = $"{prefix} product {index}",
            UnitPrice = 1m,
            CategoryId = category.Id
        }));
        await db.SaveChangesAsync();
    }
}

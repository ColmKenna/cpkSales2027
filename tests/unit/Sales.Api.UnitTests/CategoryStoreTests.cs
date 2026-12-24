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

    [Fact]
    public async Task Should_RenameUnlessASiblingHasTheName_When_CaseDiffers()
    {
        CategoryLink health = await AddAsync("Health");
        CategoryLink beauty = await AddAsync("Beauty");
        CategoryLink suncare = await AddAsync("Suncare", health);
        await AddAsync("Haircare", health);

        Assert.Equal(RenameCategoryStatus.DuplicateName, (await _store.RenameAsync(suncare.Id, "HAIRCARE")).Status);
        Assert.Equal(RenameCategoryStatus.DuplicateName, (await _store.RenameAsync(beauty.Id, "HEALTH")).Status);
        Assert.Equal(RenameCategoryStatus.NotFound, (await _store.RenameAsync(999, "Suncare")).Status);

        // A category never clashes with itself or with another branch, and a refused name leaves nothing behind.
        Assert.Equal(new CategoryLink(suncare.Id, "SUNCARE"), (await _store.RenameAsync(suncare.Id, "SUNCARE")).Category);
        Assert.Equal(RenameCategoryStatus.Renamed, (await _store.RenameAsync(suncare.Id, "Beauty")).Status);
        Assert.Equal(["Beauty", "Health"], (await _store.FindAsync(null, null))!.Subcategories.Select(c => c.Name));
        Assert.Equal(["Health", "Beauty"], (await _store.FindPathAsync(suncare.Id)).Select(c => c.Name));
        Assert.Equal([suncare.Id], (await _store.SearchAsync("beauty")).Items.Where(m => m.Path.Count == 2).Select(m => m.Id));
        Assert.Empty((await _store.SearchAsync("suncare")).Items);
    }

    [Fact]
    public async Task Should_MoveOnlyChosenProductsThatAreStillThere_When_Recategorising()
    {
        CategoryLink skincare = await AddAsync("Skincare");
        CategoryLink suncare = await AddAsync("Suncare", skincare);
        CategoryLink haircare = await AddAsync("Haircare");
        await AddProductsAsync(skincare, "SKIN", 3);
        await AddProductsAsync(haircare, "HAIR", 1);
        Guid[] skin = [.. (await _store.FindAsync(skincare.Id, null))!.Products.Select(product => product.Id)];
        Guid hair = (await _store.FindAsync(haircare.Id, null))!.Products[0].Id;

        MovedProducts? moved = await _store.MoveProductsAsync(skincare.Id, suncare.Id, [skin[0], skin[1], hair]);

        Assert.Equal(new MovedProducts(2, suncare), moved);
        Assert.Equal(["SKIN-01", "SKIN-02"], (await _store.FindAsync(suncare.Id, null))!.Products.Select(p => p.Sku));
        Assert.Equal(1, (await _store.FindAsync(skincare.Id, null))!.ProductsHere);
        Assert.Equal(1, (await _store.FindAsync(haircare.Id, null))!.ProductsHere);
        Assert.Null(await _store.MoveProductsAsync(skincare.Id, 999, skin));
    }

    [Fact]
    public async Task Should_ListOnlyTheCategorysOwnMatchingProducts_When_FilteringThem()
    {
        CategoryLink health = await AddAsync("Health");
        CategoryLink skincare = await AddAsync("Skincare", health);
        CategoryLink suncare = await AddAsync("Suncare", skincare);
        await AddProductsAsync(skincare, "SPF", 3);
        await AddProductsAsync(skincare, "WASH", 2);
        await AddProductsAsync(suncare, "SPFKIDS", 1);

        CategoryProducts all = (await _store.FindProductsAsync(skincare.Id, null, null))!;
        CategoryProducts sun = (await _store.FindProductsAsync(skincare.Id, " product spf", null))!;
        CategoryProducts later = (await _store.FindProductsAsync(skincare.Id, "spf", "SPF-02"))!;

        Assert.Equal([health, skincare], all.Path);
        Assert.Equal(["SPF-01", "SPF-02", "SPF-03", "WASH-01", "WASH-02"], all.Products.Select(p => p.Sku));
        Assert.Equal((3, null), (sun.Matching, sun.Next));
        Assert.Equal(["SPF-01", "SPF-02", "SPF-03"], sun.Products.Select(p => p.Sku));
        Assert.Equal(3, later.Matching); // Counts the pages before this one too.
        Assert.Equal(["SPF-03"], later.Products.Select(p => p.Sku));
        Assert.Empty((await _store.FindProductsAsync(skincare.Id, "spf wash", null))!.Products);
        Assert.Null(await _store.FindProductsAsync(999, null, null));
    }

    [Fact]
    public async Task Should_MoveEverythingBeneath_When_TheMoveIsWhatWasExpected()
    {
        CategoryLink health = await AddAsync("Health");
        CategoryLink suncare = await AddAsync("Suncare", health);
        CategoryLink kids = await AddAsync("Kids", suncare);
        CategoryLink sprays = await AddAsync("Sprays", kids);
        CategoryLink seasonal = await AddAsync("Seasonal");
        await AddProductsAsync(suncare, "SUN", 2);
        await AddProductsAsync(sprays, "SPRAY", 3);

        CategoryMovePreview preview = (await _store.PreviewMoveAsync(suncare.Id, seasonal.Id))!;
        Assert.Equal([health, suncare], preview.Path);
        Assert.Equal([seasonal], preview.Destination);
        Assert.Equal((CategoryMoveStatus.Allowed, new CategoryMoveImpact(2, 5)), (preview.Status, preview.Impact));

        // A preview changes nothing, and neither does a move that expects something else.
        Assert.Equal(MoveCategoryStatus.Refused, await MoveAsync(suncare, seasonal, new CategoryMoveImpact(2, 4)));
        Assert.Equal(MoveCategoryStatus.Refused, await MoveAsync(suncare, seasonal, new CategoryMoveImpact(1, 5)));
        Assert.Equal([health, suncare], await _store.FindPathAsync(suncare.Id));

        Assert.Equal(MoveCategoryStatus.Moved, await MoveAsync(suncare, seasonal, preview.Impact));
        Assert.Equal([seasonal, suncare, kids, sprays], await _store.FindPathAsync(sprays.Id));
        Assert.Equal(5, (await _store.FindAsync(seasonal.Id, null))!.ProductsBeneath);
        Assert.Equal(0, (await _store.FindAsync(health.Id, null))!.ProductsBeneath);

        Assert.Equal(MoveCategoryStatus.Moved, await MoveAsync(kids, null, new CategoryMoveImpact(1, 3)));
        Assert.Equal([kids, sprays], await _store.FindPathAsync(sprays.Id));
    }

    [Fact]
    public async Task Should_SayWhyAndMoveNothing_When_TheDestinationIsNotAllowed()
    {
        CategoryLink health = await AddAsync("Health");
        CategoryLink suncare = await AddAsync("Suncare", health);
        CategoryLink kids = await AddAsync("Kids", suncare);
        CategoryLink sprays = await AddAsync("Sprays", kids);
        CategoryLink seasonal = await AddAsync("Seasonal");
        await AddAsync("SUNCARE", seasonal);
        await AddAsync("KIDS");

        await AssertRefusedAsync(CategoryMoveStatus.InsideItself, suncare, suncare);
        await AssertRefusedAsync(CategoryMoveStatus.InsideItself, suncare, kids);
        await AssertRefusedAsync(CategoryMoveStatus.InsideItself, health, sprays);
        await AssertRefusedAsync(CategoryMoveStatus.AlreadyThere, suncare, health);
        await AssertRefusedAsync(CategoryMoveStatus.AlreadyThere, health, null);
        await AssertRefusedAsync(CategoryMoveStatus.DuplicateName, suncare, seasonal);
        await AssertRefusedAsync(CategoryMoveStatus.DuplicateName, kids, null);
        Assert.Null(await _store.PreviewMoveAsync(999, null));
        Assert.Null(await _store.PreviewMoveAsync(suncare.Id, 999));
        Assert.Equal(MoveCategoryStatus.NotFound, await MoveAsync(suncare, new CategoryLink(999, ""), new(2, 0)));
        Assert.Equal([health, suncare, kids, sprays], await _store.FindPathAsync(sprays.Id));

        async Task AssertRefusedAsync(CategoryMoveStatus why, CategoryLink category, CategoryLink? parent)
        {
            CategoryMovePreview preview = (await _store.PreviewMoveAsync(category.Id, parent?.Id))!;
            Assert.Equal(why, preview.Status);
            Assert.Equal(MoveCategoryStatus.Refused, await MoveAsync(category, parent, preview.Impact));
        }
    }

    private async Task<MoveCategoryStatus> MoveAsync(
        CategoryLink category, CategoryLink? parent, CategoryMoveImpact expected) =>
        (await _store.MoveAsync(category.Id, parent?.Id, expected)).Status;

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

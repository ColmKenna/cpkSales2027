using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

internal sealed record CategoryLink(int Id, string Name);

internal sealed record SubcategorySummary(int Id, string Name, int ProductsBeneath);

/// <summary>
///     A category with its subcategories and one page of the products directly in it. Path runs from the top
///     of the tree to the category itself, and is empty for the top of the tree. ProductsBeneath includes
///     ProductsHere. Next is the SKU of the last product shown.
/// </summary>
internal sealed record CategoryPage(
    IReadOnlyList<CategoryLink> Path,
    int ProductsBeneath,
    int ProductsHere,
    IReadOnlyList<SubcategorySummary> Subcategories,
    IReadOnlyList<CatalogItemSummary> Products,
    string? Next);

/// <summary>A category found by name. Path holds every name from the top of the tree to its own.</summary>
internal sealed record CategoryMatch(int Id, IReadOnlyList<string> Path);

internal sealed record CategoryMatches(IReadOnlyList<CategoryMatch> Items, bool HasMore);

internal enum AddCategoryStatus
{
    Added,
    ParentNotFound,
    DuplicateName
}

internal readonly record struct AddCategoryResult(AddCategoryStatus Status, CategoryLink? Category = null);

internal enum RenameCategoryStatus
{
    Renamed,
    NotFound,
    DuplicateName
}

internal readonly record struct RenameCategoryResult(RenameCategoryStatus Status, CategoryLink? Category = null);

/// <summary>How many products went to the destination.</summary>
internal sealed record MovedProducts(int Count, CategoryLink Destination);

/// <summary>What stands in the way of moving a category, or that nothing does.</summary>
internal enum CategoryMoveStatus
{
    Allowed,
    AlreadyThere,
    InsideItself,
    DuplicateName
}

/// <summary>Everything that moves along with a category, at every level beneath it.</summary>
internal sealed record CategoryMoveImpact(int Subcategories, int Products);

/// <summary>
///     What moving a category would do. Both paths run from the top of the tree. Path ends with the category
///     itself, and Destination with its new parent, so it is empty for the top of the tree.
/// </summary>
internal sealed record CategoryMovePreview(
    IReadOnlyList<CategoryLink> Path,
    IReadOnlyList<CategoryLink> Destination,
    CategoryMoveStatus Status,
    CategoryMoveImpact Impact);

internal enum MoveCategoryStatus
{
    Moved,
    NotFound,
    Refused
}

/// <param name="Move">What was moved, and from where to where. Null unless it was.</param>
internal readonly record struct MoveCategoryResult(MoveCategoryStatus Status, CategoryMovePreview? Move = null);

/// <summary>
///     Browses, searches, adds, renames and moves product categories, and moves products between them. A name is
///     unique among the categories that share a parent, ignoring case, so the same name can appear in different
///     branches.
/// </summary>
internal sealed class CategoryStore(OrderingDbContext db)
{
    private const int PageLimit = CursorPagination.DefaultPageLimit;

    /// <summary>
    ///     Reads a category, or the top of the tree when the id is null. Returns null when there is no such
    ///     category.
    /// </summary>
    public async Task<CategoryPage?> FindAsync(
        int? categoryId, string? afterSku, CancellationToken cancellationToken = default)
    {
        CategoryTree tree = await LoadTreeAsync(cancellationToken);
        SubcategorySummary[] subcategories =
        [
            .. tree.ChildrenOf(categoryId)
                .Select(child => new SubcategorySummary(child.Id, child.Name, tree.CountBeneath(child)))
        ];
        if (categoryId is not { } id)
            return new CategoryPage([], subcategories.Sum(child => child.ProductsBeneath), 0, subcategories, [], null);

        if (tree.Find(id) is not { } category)
            return null;

        IQueryable<CatalogItem> items = db.CatalogItems.AsNoTracking().Where(item => item.CategoryId == id);
        if (!string.IsNullOrEmpty(afterSku))
            items = items.Where(item => string.Compare(item.Sku, afterSku) > 0);
        List<CatalogItemSummary> products = await items
            .OrderBy(item => item.Sku)
            .Take(PageLimit + 1)
            .Select(item => new CatalogItemSummary(
                item.Id, item.Sku, item.Name, item.UnitPrice, new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep)))
            .ToListAsync(cancellationToken);
        string? next = CursorPagination.TrimLookahead(products, PageLimit) ? products[^1].Sku : null;

        return new CategoryPage(
            LinksTo(tree, category),
            tree.CountBeneath(category),
            category.ProductsHere,
            subcategories,
            products,
            next);
    }

    /// <summary>Finds the categories whose names contain the text, ignoring case, in the order of their paths.</summary>
    public async Task<CategoryMatches> SearchAsync(string text, CancellationToken cancellationToken = default)
    {
        CategoryTree tree = await LoadTreeAsync(cancellationToken);
        List<CategoryMatch> matches = tree.Search(NameRules.Normalize(text))
            .Take(PageLimit + 1)
            .Select(path => new CategoryMatch(path[^1].Id, [.. path.Select(node => node.Name)]))
            .ToList();
        bool hasMore = CursorPagination.TrimLookahead(matches, PageLimit);
        return new CategoryMatches(matches, hasMore);
    }

    /// <summary>The categories from the top of the tree down to this one, or none when it does not exist.</summary>
    public async Task<IReadOnlyList<CategoryLink>> FindPathAsync(
        int categoryId, CancellationToken cancellationToken = default)
    {
        CategoryTree tree = await LoadTreeAsync(cancellationToken);
        return tree.Find(categoryId) is { } category ? LinksTo(tree, category) : [];
    }

    public Task<bool> ExistsAsync(int categoryId, CancellationToken cancellationToken = default) =>
        db.Categories.AnyAsync(c => c.Id == categoryId, cancellationToken);

    /// <summary>Adds a category under a parent, or at the top of the tree when the parent is null.</summary>
    public async Task<AddCategoryResult> AddAsync(
        string name, int? parentId, CancellationToken cancellationToken = default)
    {
        if (parentId is { } id && !await ExistsAsync(id, cancellationToken))
            return new AddCategoryResult(AddCategoryStatus.ParentNotFound);

        var category = new Category { ParentId = parentId, Name = name, NormalizedName = NameRules.Normalize(name) };
        bool added = await db.TryInsertAsync(
            category,
            () => db.Categories.AnyAsync(
                c => c.ParentId == parentId && c.NormalizedName == category.NormalizedName, cancellationToken),
            cancellationToken);

        return added
            ? new AddCategoryResult(AddCategoryStatus.Added, new CategoryLink(category.Id, category.Name))
            : new AddCategoryResult(AddCategoryStatus.DuplicateName);
    }

    /// <summary>
    ///     Gives a category another name. Everything that shows the category reads its name from here, so every
    ///     breadcrumb follows at once.
    /// </summary>
    public async Task<RenameCategoryResult> RenameAsync(
        int categoryId, string name, CancellationToken cancellationToken = default)
    {
        Category? category = await db.Categories.SingleOrDefaultAsync(c => c.Id == categoryId, cancellationToken);
        if (category is null)
            return new RenameCategoryResult(RenameCategoryStatus.NotFound);

        string normalizedName = NameRules.Normalize(name);
        int? parentId = category.ParentId;
        category.Name = name;
        category.NormalizedName = normalizedName;
        bool renamed = await db.TrySaveAsync(
            () => db.Categories.AnyAsync(
                c => c.Id != categoryId && c.ParentId == parentId && c.NormalizedName == normalizedName,
                cancellationToken),
            cancellationToken);

        return renamed
            ? new RenameCategoryResult(RenameCategoryStatus.Renamed, new CategoryLink(categoryId, name))
            : new RenameCategoryResult(RenameCategoryStatus.DuplicateName);
    }

    /// <summary>
    ///     Says what moving a category under another parent would do, or to the top of the tree when the parent is
    ///     null. Returns null when either category does not exist.
    /// </summary>
    public async Task<CategoryMovePreview?> PreviewMoveAsync(
        int categoryId, int? parentId, CancellationToken cancellationToken = default)
    {
        CategoryTree tree = await LoadTreeAsync(cancellationToken);
        CategoryNode? parent = parentId is { } id ? tree.Find(id) : null;
        if (tree.Find(categoryId) is not { } category || (parentId is not null && parent is null))
            return null;

        return new CategoryMovePreview(
            LinksTo(tree, category),
            parent is null ? [] : LinksTo(tree, parent),
            CheckMove(tree, category, parent),
            new CategoryMoveImpact(tree.WithDescendants(category).Count() - 1, tree.CountBeneath(category)));
    }

    /// <summary>
    ///     Moves a category, with everything beneath it, under another parent or to the top of the tree. Refuses
    ///     when the move is not allowed, or when it would no longer move exactly what was expected.
    /// </summary>
    public Task<MoveCategoryResult> MoveAsync(
        int categoryId, int? parentId, CategoryMoveImpact expected, CancellationToken cancellationToken = default)
    {
        // A connection that retries does not allow a transaction outside its own strategy.
        IExecutionStrategy strategy = db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(
            async cancellation =>
            {
                // Nobody else can change the tree between the check and the move. Otherwise two moves at the same
                // moment could put two categories inside each other, out of reach of the rest of the tree.
                await using IDbContextTransaction transaction =
                    await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellation);
                CategoryMovePreview? preview = await PreviewMoveAsync(categoryId, parentId, cancellation);
                if (preview is null)
                    return new MoveCategoryResult(MoveCategoryStatus.NotFound);
                if (preview.Status != CategoryMoveStatus.Allowed || preview.Impact != expected)
                    return new MoveCategoryResult(MoveCategoryStatus.Refused);

                await db.Categories
                    .Where(c => c.Id == categoryId)
                    .ExecuteUpdateAsync(c => c.SetProperty(x => x.ParentId, parentId), cancellation);
                await transaction.CommitAsync(cancellation);
                return new MoveCategoryResult(MoveCategoryStatus.Moved, preview);
            },
            cancellationToken);
    }

    /// <summary>
    ///     Moves products from one category to another. A product that is not directly in the first category, such
    ///     as one that somebody else has just moved, stays where it is. Returns null when there is no such
    ///     destination.
    /// </summary>
    public async Task<MovedProducts?> MoveProductsAsync(
        int fromId, int toId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        CategoryLink? destination = await db.Categories
            .Where(c => c.Id == toId)
            .Select(c => new CategoryLink(c.Id, c.Name))
            .SingleOrDefaultAsync(cancellationToken);
        if (destination is null)
            return null;

        int count = await db.CatalogItems
            .Where(item => item.CategoryId == fromId && productIds.Contains(item.Id))
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, toId), cancellationToken);
        return new MovedProducts(count, destination);
    }

    private static CategoryMoveStatus CheckMove(CategoryTree tree, CategoryNode category, CategoryNode? parent)
    {
        if (category.ParentId == parent?.Id)
            return CategoryMoveStatus.AlreadyThere;
        if (parent is not null && tree.IsWithin(parent, category))
            return CategoryMoveStatus.InsideItself;
        return tree.ChildrenOf(parent?.Id).Any(child => child.NormalizedName == category.NormalizedName)
            ? CategoryMoveStatus.DuplicateName
            : CategoryMoveStatus.Allowed;
    }

    private static CategoryLink[] LinksTo(CategoryTree tree, CategoryNode category) =>
        [.. tree.PathTo(category).Select(node => new CategoryLink(node.Id, node.Name))];

    private async Task<CategoryTree> LoadTreeAsync(CancellationToken cancellationToken) =>
        new(await db.Categories.AsNoTracking()
            .OrderBy(c => c.NormalizedName)
            .Select(c => new CategoryNode(
                c.Id, c.ParentId, c.Name, c.NormalizedName, db.CatalogItems.Count(item => item.CategoryId == c.Id)))
            .ToListAsync(cancellationToken));
}

using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

internal sealed record CategoryLink(int Id, string Name);

internal sealed record SubcategorySummary(int Id, string Name, int ProductsBeneath, bool IsArchived);

/// <summary>
///     A category with its subcategories and one page of the products directly in it. Path runs from the top
///     of the tree to the category itself, and is empty for the top of the tree. ProductsBeneath includes
///     ProductsHere. Next is the SKU of the last product shown. A category can only be made active again while its
///     parent is not archived.
/// </summary>
internal sealed record CategoryPage(
    IReadOnlyList<CategoryLink> Path,
    int ProductsBeneath,
    int ProductsHere,
    IReadOnlyList<SubcategorySummary> Subcategories,
    IReadOnlyList<CatalogItemSummary> Products,
    string? Next,
    bool IsArchived = false,
    bool IsParentArchived = false);

/// <summary>
///     The products directly in a category that match a search, one page at a time. Matching counts them on every
///     page. Next is the SKU of the last product shown.
/// </summary>
internal sealed record CategoryProducts(
    IReadOnlyList<CategoryLink> Path, int Matching, IReadOnlyList<CatalogItemSummary> Products, string? Next);

/// <summary>A category found by name. Path holds every name from the top of the tree to its own.</summary>
internal sealed record CategoryMatch(int Id, IReadOnlyList<string> Path, bool IsArchived = false);

internal sealed record CategoryMatches(IReadOnlyList<CategoryMatch> Items, bool HasMore);

internal enum AddCategoryStatus
{
    Added,
    ParentNotFound,
    DuplicateName
}

internal sealed record AddCategoryResult(AddCategoryStatus Status, CategoryLink? Category = null);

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
    DestinationArchived,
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
///     branches. An archived category keeps its name taken. <see cref="CategoryArchiveStore" /> archives them.
/// </summary>
internal sealed class CategoryStore(OrderingDbContext db)
{
    /// <summary>The most products that can be moved at once.</summary>
    public const int MoveProductsLimit = CursorPagination.MaxPageLimit;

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
                .Select(child => new SubcategorySummary(child.Id, child.Name, tree.CountBeneath(child), child.IsArchived))
        ];
        if (categoryId is not { } id)
            return new CategoryPage([], subcategories.Sum(child => child.ProductsBeneath), 0, subcategories, [], null);

        if (tree.Find(id) is not { } category)
            return null;

        (List<CatalogItemSummary> products, string? next) =
            await ReadPageAsync(ProductsIn(id), afterSku, PageLimit, cancellationToken);
        return new CategoryPage(
            tree.LinksTo(category),
            tree.CountBeneath(category),
            category.ProductsHere,
            subcategories,
            products,
            next,
            category.IsArchived,
            category.ParentId is { } parentId && tree.Find(parentId)!.IsArchived);
    }

    /// <summary>
    ///     Lists the products directly in a category whose name and code together contain every word of the search,
    ///     or all of them when there is no search. A page holds as many as can be moved at once. Returns null when
    ///     there is no such category.
    /// </summary>
    public async Task<CategoryProducts?> FindProductsAsync(
        int categoryId, string? search, string? afterSku, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<CategoryLink> path = await FindPathAsync(categoryId, cancellationToken);
        if (path.Count == 0)
            return null;

        IQueryable<CatalogItem> matching = ProductsIn(categoryId).Matching(search);
        int count = await matching.CountAsync(cancellationToken);
        (List<CatalogItemSummary> products, string? next) =
            await ReadPageAsync(matching, afterSku, MoveProductsLimit, cancellationToken);
        return new CategoryProducts(path, count, products, next);
    }

    /// <summary>
    ///     Finds the categories whose names contain the text, ignoring case, in the order of their paths. Archived ones
    ///     are left out unless they are asked for, because nothing can be put in them.
    /// </summary>
    public async Task<CategoryMatches> SearchAsync(
        string text, bool includeArchived = false, CancellationToken cancellationToken = default)
    {
        CategoryHierarchy tree = await LoadHierarchyAsync(cancellationToken);
        List<CategoryMatch> matches = tree.Search(NameRules.Normalize(text))
            .Where(path => includeArchived || !path[^1].IsArchived)
            .Take(PageLimit + 1)
            .Select(path => new CategoryMatch(
                path[^1].Id, [.. path.Select(node => node.Name)], path[^1].IsArchived))
            .ToList();
        bool hasMore = CursorPagination.TrimLookahead(matches, PageLimit);
        return new CategoryMatches(matches, hasMore);
    }

    /// <summary>The categories from the top of the tree down to this one, or none when it does not exist.</summary>
    public async Task<IReadOnlyList<CategoryLink>> FindPathAsync(
        int categoryId, CancellationToken cancellationToken = default)
    {
        CategoryHierarchy tree = await LoadHierarchyAsync(cancellationToken);
        return tree.Find(categoryId) is { } category ? tree.LinksTo(category) : [];
    }

    /// <summary>
    ///     Makes a change that puts something in a category, and keeps the category from being archived until the change
    ///     is saved. Returns null, without making the change, when there is no such category or it is archived.
    /// </summary>
    public Task<TResult?> ChangeIfActiveAsync<TResult>(
        int categoryId,
        Func<CategoryLink, CancellationToken, Task<TResult>> change,
        CancellationToken cancellationToken = default) where TResult : class =>
        db.InSerializableTransactionAsync(
            async cancellation =>
            {
                CategoryLink? category = await db.Categories
                    .Where(c => c.Id == categoryId && !c.IsArchived)
                    .Select(c => new CategoryLink(c.Id, c.Name))
                    .SingleOrDefaultAsync(cancellation);
                return category is null ? null : await change(category, cancellation);
            },
            cancellationToken);

    /// <summary>
    ///     Adds a category under an active parent, or at the top of the tree when the parent is null.
    /// </summary>
    public async Task<AddCategoryResult> AddAsync(
        string name, int? parentId, CancellationToken cancellationToken = default)
    {
        if (parentId is not { } id)
            return await InsertAsync(name, null, cancellationToken);

        return await ChangeIfActiveAsync(
                   id, (_, cancellation) => InsertAsync(name, id, cancellation), cancellationToken)
               ?? new AddCategoryResult(AddCategoryStatus.ParentNotFound);
    }

    private async Task<AddCategoryResult> InsertAsync(string name, int? parentId, CancellationToken cancellationToken)
    {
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
            tree.LinksTo(category),
            parent is null ? [] : tree.LinksTo(parent),
            CheckMove(tree, category, parent),
            new CategoryMoveImpact(tree.WithDescendants(category).Count() - 1, tree.CountBeneath(category)));
    }

    /// <summary>
    ///     Moves a category, with everything beneath it, under another parent or to the top of the tree. Refuses
    ///     when the move is not allowed, or when it would no longer move exactly what was expected.
    /// </summary>
    public Task<MoveCategoryResult> MoveAsync(
        int categoryId, int? parentId, CategoryMoveImpact expected, CancellationToken cancellationToken = default) =>
        // Nobody else can change the tree between the check and the move. Otherwise two moves at the same moment could
        // put two categories inside each other, out of reach of the rest of the tree.
        db.InSerializableTransactionAsync(
            async cancellation =>
            {
                CategoryMovePreview? preview = await PreviewMoveAsync(categoryId, parentId, cancellation);
                if (preview is null)
                    return new MoveCategoryResult(MoveCategoryStatus.NotFound);
                if (preview.Status != CategoryMoveStatus.Allowed || preview.Impact != expected)
                    return new MoveCategoryResult(MoveCategoryStatus.Refused);

                await db.Categories
                    .Where(c => c.Id == categoryId)
                    .ExecuteUpdateAsync(c => c.SetProperty(x => x.ParentId, parentId), cancellation);
                return new MoveCategoryResult(MoveCategoryStatus.Moved, preview);
            },
            cancellationToken);

    /// <summary>
    ///     Moves products from one category to another. A product that is not directly in the first category, such
    ///     as one that somebody else has just moved, stays where it is. Returns null when there is no such
    ///     destination or it is archived.
    /// </summary>
    public Task<MovedProducts?> MoveProductsAsync(
        int fromId, int toId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default) =>
        ChangeIfActiveAsync(
            toId,
            async (destination, cancellation) => new MovedProducts(
                await db.CatalogItems
                    .Where(item => item.CategoryId == fromId && productIds.Contains(item.Id))
                    .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, toId), cancellation),
                destination),
            cancellationToken);

    private IQueryable<CatalogItem> ProductsIn(int categoryId) =>
        db.CatalogItems.AsNoTracking().Where(item => item.CategoryId == categoryId);

    /// <summary>Reads one page in the order of the SKUs, and the SKU to continue after when there are more.</summary>
    private static async Task<(List<CatalogItemSummary> Products, string? Next)> ReadPageAsync(
        IQueryable<CatalogItem> items, string? afterSku, int limit, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(afterSku))
            items = items.Where(item => string.Compare(item.Sku, afterSku) > 0);
        List<CatalogItemSummary> products = await items
            .OrderBy(item => item.Sku)
            .Take(limit + 1)
            .Select(item => new CatalogItemSummary(
                item.Id, item.Sku, item.Name, item.UnitPrice, new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep)))
            .ToListAsync(cancellationToken);
        string? next = CursorPagination.TrimLookahead(products, limit) ? products[^1].Sku : null;
        return (products, next);
    }

    private static CategoryMoveStatus CheckMove(CategoryTree tree, CategoryNode category, CategoryNode? parent)
    {
        if (category.ParentId == parent?.Id)
            return CategoryMoveStatus.AlreadyThere;
        if (parent is not null && tree.IsWithin(parent, category))
            return CategoryMoveStatus.InsideItself;
        if (parent is { IsArchived: true })
            return CategoryMoveStatus.DestinationArchived;
        return tree.ChildrenOf(parent?.Id).Any(child => child.NormalizedName == category.NormalizedName)
            ? CategoryMoveStatus.DuplicateName
            : CategoryMoveStatus.Allowed;
    }

    /// <summary>Reads the whole category hierarchy, with archived categories and without product counts.</summary>
    public Task<CategoryHierarchy> LoadHierarchyAsync(CancellationToken cancellationToken) =>
        LoadHierarchyAsync(db, cancellationToken);

    /// <summary>Reads the whole category hierarchy, with archived categories and without product counts.</summary>
    internal static async Task<CategoryHierarchy> LoadHierarchyAsync(
        OrderingDbContext db, CancellationToken cancellationToken) =>
        new(await db.Categories.AsNoTracking()
            .OrderBy(c => c.NormalizedName)
            .Select(c => new CategoryHierarchyNode(c.Id, c.ParentId, c.Name, c.NormalizedName, c.IsArchived))
            .ToListAsync(cancellationToken));

    /// <summary>Reads the whole tree, with archived categories and how many products each category holds.</summary>
    public async Task<CategoryTree> LoadTreeAsync(CancellationToken cancellationToken) =>
        new(await db.Categories.AsNoTracking()
            .OrderBy(c => c.NormalizedName)
            .Select(c => new CategoryNode(
                c.Id, c.ParentId, c.Name, c.NormalizedName, c.IsArchived,
                db.CatalogItems.Count(item => item.CategoryId == c.Id)))
            .ToListAsync(cancellationToken));
}

using Microsoft.EntityFrameworkCore;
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

/// <summary>
///     Browses, searches and adds product categories. A name is unique among the categories that share a
///     parent, ignoring case, so the same name can appear in different branches.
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

    private static CategoryLink[] LinksTo(CategoryTree tree, CategoryNode category) =>
        [.. tree.PathTo(category).Select(node => new CategoryLink(node.Id, node.Name))];

    private async Task<CategoryTree> LoadTreeAsync(CancellationToken cancellationToken) =>
        new(await db.Categories.AsNoTracking()
            .OrderBy(c => c.NormalizedName)
            .Select(c => new CategoryNode(
                c.Id, c.ParentId, c.Name, c.NormalizedName, db.CatalogItems.Count(item => item.CategoryId == c.Id)))
            .ToListAsync(cancellationToken));
}

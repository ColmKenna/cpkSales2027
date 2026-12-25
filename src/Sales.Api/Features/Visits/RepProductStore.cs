using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A product as a rep sees it. UnitPrice is its base price now, without tax. One that is unavailable can be counted
///     but not ordered. RunOutRemaining is how much is left of one that Head Office put in run-out, in its unit.
/// </summary>
internal sealed record RepProduct(
    Guid Id,
    string Sku,
    string Name,
    decimal UnitPrice,
    ProductMeasure Measure,
    ProductAvailability Availability = ProductAvailability.Active,
    decimal? RunOutRemaining = null)
{
    internal bool IsOrderable => Availability != ProductAvailability.Unavailable;
}

/// <summary>The first products that match a search. HasMore says that others match too.</summary>
internal sealed record RepProductMatches(IReadOnlyList<RepProduct> Items, bool HasMore);

/// <summary>An active range that a rep can look at on the order pad.</summary>
internal sealed record RepRange(int Id, string Name);

/// <summary>Finds products for a rep. Restricted products that the rep has no permission for are never included.</summary>
internal sealed class RepProductStore(OrderingDbContext db)
{
    public const int PageLimit = 20;

    /// <summary>The products that the rep may see now: unrestricted ones, and those they have active permission for.</summary>
    public IQueryable<CatalogItem> VisibleTo(string repId) =>
        db.CatalogItems.AsNoTracking().Where(item => item.RestrictionGroupId == null ||
            db.RestrictionPermissions.Any(p => p.RepId == repId && p.RestrictionGroupId == item.RestrictionGroupId &&
                p.IsActive && !p.RestrictionGroup.IsArchived));

    /// <summary>
    ///     Lists products by name: those whose name and code together contain every word of the search, that are
    ///     in the category or beneath it when one is given, and that are in the active range when one is given. The answer has every page up to the last one asked for.
    /// </summary>
    /// <param name="orderableOnly">Whether to leave out products that cannot be ordered now.</param>
    public async Task<RepProductMatches> SearchAsync(
        string repId,
        string? search,
        int? categoryId = null,
        int? rangeId = null,
        int pages = 1,
        bool orderableOnly = false,
        CancellationToken cancellationToken = default)
    {
        IQueryable<CatalogItem> products = VisibleTo(repId);
        if (categoryId is { } id)
        {
            CategoryHierarchy tree = await CategoryStore.LoadHierarchyAsync(db, cancellationToken);
            int?[] categoryIds = tree.Find(id) is { } category
                ? [.. tree.WithDescendants(category).Select(node => (int?)node.Id)]
                : [];
            products = products.Where(item => categoryIds.Contains(item.CategoryId));
        }

        if (rangeId is { } range)
            products = products.Where(item => db.ProductRanges.Any(r =>
                r.Id == range && !r.IsArchived && r.Products.Any(link => link.ProductId == item.Id)));

        if (orderableOnly)
        {
            IQueryable<CatalogItem> orderable = db.OrderableItems();
            products = products.Where(item => orderable.Any(other => other.Id == item.Id));
        }

        List<RepProduct> rows = await Describe(products
                .Matching(search)
                .OrderBy(item => item.Name)
                .ThenBy(item => item.Sku)
                .Take(pages * PageLimit + 1))
            .ToListAsync(cancellationToken);
        bool hasMore = CursorPagination.TrimLookahead(rows, pages * PageLimit);
        return new RepProductMatches(rows, hasMore);
    }

    /// <summary>Reads the products with these ids. It leaves out any that the rep may not see now.</summary>
    public async Task<IReadOnlyList<RepProduct>> ReadAsync(
        string repId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default) =>
        await Describe(VisibleTo(repId).Where(item => productIds.Contains(item.Id))).ToListAsync(cancellationToken);

    /// <summary>
    ///     Lists the categories with at least one product that the rep may see, in the category or beneath it. One
    ///     that holds only restricted products is left out, because its name could give them away.
    /// </summary>
    public async Task<IReadOnlyList<CategoryMatch>> ReadCategoriesAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        CategoryTree tree = await LoadTreeAsync(VisibleTo(repId), cancellationToken);
        return
        [
            .. tree.InTreeOrder()
                .Where(node => tree.CountBeneath(node) > 0)
                .Select(node => new CategoryMatch(node.Id, [.. tree.PathTo(node).Select(step => step.Name)]))
        ];
    }

    /// <summary>
    ///     Lists the active ranges with at least one product that the rep may see. One that holds only restricted
    ///     products is left out, because its name could give them away. Every rep has every active range.
    /// </summary>
    public async Task<IReadOnlyList<RepRange>> ReadRangesAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        IQueryable<CatalogItem> visible = VisibleTo(repId);
        return await db.ProductRanges
            .Where(range => !range.IsArchived &&
                range.Products.Any(link => visible.Any(item => item.Id == link.ProductId)))
            .OrderBy(range => range.NormalizedName)
            .Select(range => new RepRange(range.Id, range.Name))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    ///     Reads the paths of categories that a record is linked to already. Unlike <see cref="ReadCategoriesAsync" />,
    ///     it includes ones that are empty or archived now. It leaves out any whose path has a category that holds
    ///     only products that the rep may not see.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, IReadOnlyList<string>>> ReadCategoryPathsAsync(
        string repId, IReadOnlyCollection<int> categoryIds, CancellationToken cancellationToken = default)
    {
        if (categoryIds.Count == 0)
            return new Dictionary<int, IReadOnlyList<string>>();

        CategoryHierarchy tree = await CategoryStore.LoadHierarchyAsync(db, cancellationToken);
        List<IReadOnlyList<CategoryHierarchyNode>> paths =
        [
            .. categoryIds.Distinct().Select(id => tree.PathTo(tree.Find(id)!))
        ];
        int?[] scopedCategoryIds =
        [
            .. paths.Select(path => path[0])
                .Distinct()
                .SelectMany(tree.WithDescendants)
                .Select(node => (int?)node.Id)
        ];

        IQueryable<CatalogItem> visible = VisibleTo(repId);
        var categoryPresence = await db.CatalogItems.AsNoTracking()
            .Where(item => scopedCategoryIds.Contains(item.CategoryId))
            .Select(item => new
            {
                CategoryId = item.CategoryId!.Value,
                IsVisible = visible.Any(v => v.Id == item.Id)
            })
            .Distinct()
            .ToListAsync(cancellationToken);

        HashSet<int> nonEmptyCategories = [.. categoryPresence.Select(row => row.CategoryId)];
        HashSet<int> visibleCategories =
        [
            .. categoryPresence.Where(row => row.IsVisible).Select(row => row.CategoryId)
        ];

        return paths
            .Where(path => path.All(IsStepAllowed))
            .ToDictionary(path => path[^1].Id, IReadOnlyList<string> (path) => [.. path.Select(step => step.Name)]);

        bool IsStepAllowed(CategoryHierarchyNode step)
        {
            bool hasAny = false;
            foreach (CategoryHierarchyNode descendant in tree.WithDescendants(step))
            {
                if (visibleCategories.Contains(descendant.Id))
                    return true;
                if (nonEmptyCategories.Contains(descendant.Id))
                    hasAny = true;
            }

            return !hasAny;
        }
    }

    private IQueryable<RepProduct> Describe(IQueryable<CatalogItem> products)
    {
        IQueryable<CatalogItem> orderable = db.OrderableItems();
        IQueryable<RunOutStock> runOut = db.RunOutStocks();
        return products.Select(item => new RepProduct(
            item.Id,
            item.Sku,
            item.Name,
            item.UnitPrice,
            new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep),
            orderable.Any(other => other.Id == item.Id)
                ? item.MarkedAs
                : ProductAvailability.Unavailable,
            item.MarkedAs == ProductAvailability.RunOut
                ? runOut.Where(stock => stock.ProductId == item.Id).Select(stock => (decimal?)stock.Remaining).First()
                : null));
    }

    /// <summary>Reads every category, counting only these products.</summary>
    private async Task<CategoryTree> LoadTreeAsync(
        IQueryable<CatalogItem> products, CancellationToken cancellationToken) =>
        new(await db.Categories.AsNoTracking()
            .OrderBy(c => c.NormalizedName)
            .Select(c => new CategoryNode(
                c.Id, c.ParentId, c.Name, c.NormalizedName, c.IsArchived, products.Count(item => item.CategoryId == c.Id)))
            .ToListAsync(cancellationToken));
}

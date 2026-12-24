using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Visits;

/// <summary>A product as a rep sees it. UnitPrice is its base price now, without tax.</summary>
internal sealed record RepProduct(Guid Id, string Sku, string Name, decimal UnitPrice, ProductMeasure Measure);

/// <summary>The first products that match a search. HasMore says that others match too.</summary>
internal sealed record RepProductMatches(IReadOnlyList<RepProduct> Items, bool HasMore);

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
    ///     Lists products by name: those whose name and code together contain every word of the search, and that
    ///     are in the category or beneath it when one is given. The answer has every page up to the last one asked for.
    /// </summary>
    public async Task<RepProductMatches> SearchAsync(
        string repId,
        string? search,
        int? categoryId = null,
        int pages = 1,
        CancellationToken cancellationToken = default)
    {
        IQueryable<CatalogItem> products = VisibleTo(repId);
        if (categoryId is { } id)
        {
            CategoryTree tree = await LoadTreeAsync(products, cancellationToken);
            int?[] categoryIds = tree.Find(id) is { } category
                ? [.. tree.WithDescendants(category).Select(node => (int?)node.Id)]
                : [];
            products = products.Where(item => categoryIds.Contains(item.CategoryId));
        }

        List<RepProduct> rows = await products
            .Matching(search)
            .OrderBy(item => item.Name)
            .ThenBy(item => item.Sku)
            .Take(pages * PageLimit + 1)
            .Select(item => new RepProduct(
                item.Id, item.Sku, item.Name, item.UnitPrice, new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep)))
            .ToListAsync(cancellationToken);
        bool hasMore = CursorPagination.TrimLookahead(rows, pages * PageLimit);
        return new RepProductMatches(rows, hasMore);
    }

    /// <summary>Reads the products with these ids. It leaves out any that the rep may not see now.</summary>
    public async Task<IReadOnlyList<RepProduct>> ReadAsync(
        string repId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default) =>
        await VisibleTo(repId)
            .Where(item => productIds.Contains(item.Id))
            .Select(item => new RepProduct(
                item.Id, item.Sku, item.Name, item.UnitPrice, new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep)))
            .ToListAsync(cancellationToken);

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
    ///     Reads the paths of categories that a record is linked to already. Unlike <see cref="ReadCategoriesAsync" />,
    ///     it includes ones that are empty or archived now. It leaves out any whose path has a category that holds
    ///     only products that the rep may not see.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, IReadOnlyList<string>>> ReadCategoryPathsAsync(
        string repId, IReadOnlyCollection<int> categoryIds, CancellationToken cancellationToken = default)
    {
        if (categoryIds.Count == 0)
            return new Dictionary<int, IReadOnlyList<string>>();

        CategoryTree all = await LoadTreeAsync(db.CatalogItems, cancellationToken);
        CategoryTree visible = await LoadTreeAsync(VisibleTo(repId), cancellationToken);
        return categoryIds.Distinct()
            .Select(id => all.PathTo(all.Find(id)!))
            .Where(path => path.All(step =>
                all.CountBeneath(step) == 0 || visible.CountBeneath(visible.Find(step.Id)!) > 0))
            .ToDictionary(path => path[^1].Id, IReadOnlyList<string> (path) => [.. path.Select(step => step.Name)]);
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

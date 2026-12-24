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
            CategoryTree tree = await LoadTreeAsync(repId, cancellationToken);
            int?[] categoryIds = tree.Find(id) is { } category
                ? [.. tree.WithDescendants(category).Select(node => (int?)node.Id)]
                : [];
            products = products.Where(item => categoryIds.Contains(item.CategoryId));
        }

        // A code is stored in upper case already.
        foreach (string word in NameRules.SplitWords(search))
            products = products.Where(item => item.Name.ToUpper().Contains(word) || item.Sku.Contains(word));

        List<RepProduct> rows = await products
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
        CategoryTree tree = await LoadTreeAsync(repId, cancellationToken);
        return
        [
            .. tree.InTreeOrder()
                .Where(node => tree.CountBeneath(node) > 0)
                .Select(node => new CategoryMatch(node.Id, [.. tree.PathTo(node).Select(step => step.Name)]))
        ];
    }

    private async Task<CategoryTree> LoadTreeAsync(string repId, CancellationToken cancellationToken)
    {
        IQueryable<CatalogItem> visible = VisibleTo(repId);
        return new CategoryTree(await db.Categories.AsNoTracking()
            .OrderBy(c => c.NormalizedName)
            .Select(c => new CategoryNode(
                c.Id, c.ParentId, c.Name, c.NormalizedName, visible.Count(item => item.CategoryId == c.Id)))
            .ToListAsync(cancellationToken));
    }
}

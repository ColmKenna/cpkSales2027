using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

/// <summary>What to find products by. A product must match every part that is given.</summary>
/// <param name="Text">Words that the product's name and code together contain.</param>
/// <param name="BrandId">The product's primary brand or one of its alternative brands.</param>
/// <param name="CategoryId">The category that the product is in or beneath.</param>
/// <param name="IncludeUnavailable">Whether to find unavailable products and those in archived categories too.</param>
/// <param name="InRangeId">The range that the product is in.</param>
/// <param name="NotInRangeId">A range that the product is not in.</param>
internal sealed record ProductSearch(
    string? Text = null,
    int? BrandId = null,
    int? SupplierId = null,
    int? CategoryId = null,
    bool IncludeUnavailable = false,
    int? InRangeId = null,
    int? NotInRangeId = null);

/// <param name="CategoryPath">Names from the top of the tree. Empty for a product without a category.</param>
internal sealed record ProductMatch(
    CatalogItemSummary Item,
    IReadOnlyList<string> CategoryPath,
    string? PrimaryBrand,
    ProductAvailability Availability);

/// <summary>
///     One page of the products that match a search. Matching counts them on every page. Next is the SKU of the last
///     product shown.
/// </summary>
internal sealed record ProductMatches(int Matching, IReadOnlyList<ProductMatch> Items, string? Next);

/// <summary>Finds products for Head Office, which sees restricted ones too.</summary>
internal sealed class ProductSearchStore(OrderingDbContext db)
{
    public const int PageLimit = CursorPagination.DefaultPageLimit;

    /// <summary>Lists the matching products in the order of their SKUs.</summary>
    /// <param name="tree">The whole category tree, to look beneath a category and to name each product's own.</param>
    /// <param name="limit">The most products to list.</param>
    public async Task<ProductMatches> SearchAsync(
        ProductSearch search,
        string? afterSku,
        CategoryTree tree,
        int limit = PageLimit,
        CancellationToken cancellationToken = default)
    {
        IQueryable<CatalogItem> matching = Matching(search, tree);
        int count = await matching.CountAsync(cancellationToken);
        if (!string.IsNullOrEmpty(afterSku))
            matching = matching.Where(item => string.Compare(item.Sku, afterSku) > 0);

        IQueryable<CatalogItem> orderable = db.OrderableItems();
        var rows = await matching
            .OrderBy(item => item.Sku)
            .Take(limit + 1)
            .Select(item => new
            {
                Item = new CatalogItemSummary(
                    item.Id, item.Sku, item.Name, item.UnitPrice, new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep)),
                item.CategoryId,
                PrimaryBrand = item.PrimaryBrand == null ? null : item.PrimaryBrand.Name,
                Availability = orderable.Any(other => other.Id == item.Id)
                    ? ProductAvailability.Active
                    : ProductAvailability.Unavailable
            })
            .ToListAsync(cancellationToken);
        string? next = CursorPagination.TrimLookahead(rows, limit) ? rows[^1].Item.Sku : null;
        return new ProductMatches(
            count,
            [
                .. rows.Select(row => new ProductMatch(
                    row.Item,
                    row.CategoryId is { } id && tree.Find(id) is { } category
                        ? [.. tree.PathTo(category).Select(node => node.Name)]
                        : [],
                    row.PrimaryBrand,
                    row.Availability))
            ],
            next);
    }

    private IQueryable<CatalogItem> Matching(ProductSearch search, CategoryTree tree)
    {
        IQueryable<CatalogItem> products = db.CatalogItems.AsNoTracking().Matching(search.Text);
        if (search.BrandId is { } brandId)
            products = products.Where(item => item.PrimaryBrandId == brandId ||
                db.AlternativeBrands.Any(link => link.ProductId == item.Id && link.BrandId == brandId));
        if (search.SupplierId is { } supplierId)
            products = products.Where(item => item.SupplierId == supplierId);
        if (search.CategoryId is { } categoryId)
        {
            int?[] categoryIds = tree.Find(categoryId) is { } category
                ? [.. tree.WithDescendants(category).Select(node => (int?)node.Id)]
                : [];
            products = products.Where(item => categoryIds.Contains(item.CategoryId));
        }

        if (search.InRangeId is { } inRangeId)
            products = products.Where(item =>
                db.RangeProducts.Any(link => link.RangeId == inRangeId && link.ProductId == item.Id));
        if (search.NotInRangeId is { } notInRangeId)
            products = products.Where(item =>
                !db.RangeProducts.Any(link => link.RangeId == notInRangeId && link.ProductId == item.Id));

        if (search.IncludeUnavailable)
            return products;

        IQueryable<CatalogItem> orderable = db.OrderableItems();
        return products.Where(item => (item.Category == null || !item.Category.IsArchived) &&
            orderable.Any(other => other.Id == item.Id));
    }
}

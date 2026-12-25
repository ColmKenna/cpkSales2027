using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

internal static class CatalogItemQueries
{
    /// <summary>Keeps the products whose name and code together contain every word of the search.</summary>
    public static IQueryable<CatalogItem> Matching(this IQueryable<CatalogItem> products, string? search)
    {
        // A code is stored in upper case already.
        foreach (string word in NameRules.SplitWords(search))
            products = products.Where(item => item.Name.ToUpper().Contains(word) || item.Sku.Contains(word));

        return products;
    }

    /// <summary>Keeps the products that have one of the brands, as their primary brand or as an alternative one.</summary>
    public static IQueryable<CatalogItem> WithAnyBrand(
        this IQueryable<CatalogItem> products, OrderingDbContext db, IReadOnlyCollection<int> brandIds) =>
        products.Where(item =>
            (item.PrimaryBrandId != null && brandIds.Contains(item.PrimaryBrandId.Value)) ||
            db.AlternativeBrands.Any(link => link.ProductId == item.Id && brandIds.Contains(link.BrandId)));
}

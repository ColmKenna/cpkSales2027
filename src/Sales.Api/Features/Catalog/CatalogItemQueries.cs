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
}

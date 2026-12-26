using System.Linq.Expressions;

namespace Sales.Api.Features.Catalog;

internal static class CatalogProjections
{
    public static readonly Expression<Func<CatalogItem, CatalogItemSummary>> ToSummary = item => new CatalogItemSummary(
        item.Id,
        item.Sku,
        item.Name,
        item.UnitPrice,
        new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep));

    public static readonly Func<CatalogItem, CatalogItemSummary> MapToSummary = ToSummary.Compile();
}

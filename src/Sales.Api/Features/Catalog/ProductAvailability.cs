using System.Text.Json.Serialization;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

/// <summary>Whether a product can be ordered now, and what to say about it. The numbers are stored, so they must not change.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProductAvailability>))]
public enum ProductAvailability
{
    Active = 0,

    /// <summary>No longer in an active range. It cannot be put on an order, but reps can still count it.</summary>
    Unavailable = 1,

    /// <summary>Coming to an end. It can still be ordered, and says that it is ending.</summary>
    Discontinuing = 2
}

internal static class ProductAvailabilityQueries
{
    /// <summary>
    ///     The products that can be ordered now: those in an active range, and those that were never in any range. A
    ///     product whose ranges are all archived, or that was taken out of its last one, is not among them.
    /// </summary>
    public static IQueryable<CatalogItem> OrderableItems(this OrderingDbContext db) =>
        db.CatalogItems.Where(item =>
            db.ProductRanges.Any(range => !range.IsArchived && range.Products.Any(link => link.ProductId == item.Id)) ||
            (!item.HasLeftRange && !db.RangeProducts.Any(link => link.ProductId == item.Id)));
}

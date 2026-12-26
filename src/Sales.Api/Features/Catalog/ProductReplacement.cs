using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

/// <summary>Says that one product replaces another. A product can have any number of replacements, and replace several.</summary>
internal sealed class ProductReplacement
{
    /// <summary>The old product.</summary>
    public Guid ProductId { get; init; }

    /// <summary>The product that replaces it.</summary>
    public Guid ReplacementId { get; init; }
}

/// <summary>A product at the other end of a link, as Head Office sees it.</summary>
internal sealed record LinkedProduct(Guid Id, string Sku, string Name, ProductAvailability Availability);

/// <param name="ReplacedBy">The products that replace it.</param>
/// <param name="Replaces">The products that it replaces.</param>
internal sealed record ProductReplacements(
    IReadOnlyList<LinkedProduct> ReplacedBy, IReadOnlyList<LinkedProduct> Replaces);

internal static class ProductReplacementQueries
{
    /// <summary>
    ///     Reads the products that replace each of these. It follows no chain: a replacement that is replaced itself is
    ///     still the one that is read.
    /// </summary>
    /// <param name="among">The products that may be read. Any other replacement is left out.</param>
    public static async Task<ILookup<Guid, LinkedProduct>> ReadReplacementsAsync(
        this OrderingDbContext db,
        IReadOnlyCollection<Guid> productIds,
        IQueryable<CatalogItem> among,
        CancellationToken cancellationToken)
    {
        // Read in two steps, because SQL Server otherwise works out the state of every product in the catalogue.
        List<ProductReplacement> links = productIds.Count == 0
            ? []
            : await db.ProductReplacements.AsNoTracking()
                .Where(link => productIds.Contains(link.ProductId))
                .ToListAsync(cancellationToken);
        if (links.Count == 0)
            return Array.Empty<LinkedProduct>().ToLookup(product => product.Id);

        Guid[] replacementIds = [.. links.Select(link => link.ReplacementId).Distinct()];
        IQueryable<CatalogItem> listed = db.ListedItems();
        List<LinkedProduct> replacements = await among
            .Where(item => replacementIds.Contains(item.Id))
            .OrderBy(item => item.Name)
            .ThenBy(item => item.Sku)
            .Select(item => new LinkedProduct(
                item.Id,
                item.Sku,
                item.Name,
                listed.Any(other => other.Id == item.Id) ? item.MarkedAs : ProductAvailability.Unavailable))
            .ToListAsync(cancellationToken);

        ILookup<Guid, Guid> replaces = links.ToLookup(link => link.ReplacementId, link => link.ProductId);
        return replacements
            .SelectMany(replacement => replaces[replacement.Id].Select(productId => (productId, replacement)))
            .ToLookup(link => link.productId, link => link.replacement);
    }
}

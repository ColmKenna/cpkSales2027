using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

/// <summary>Catalog items for local development.</summary>
internal static class SampleCatalog
{
    public static readonly Guid StarterPackId = Guid.Parse("11111111-1111-1111-1111-111111111101");
    public static readonly Guid ProLicenseId = Guid.Parse("11111111-1111-1111-1111-111111111102");
    public static readonly Guid EnterpriseSupportId = Guid.Parse("11111111-1111-1111-1111-111111111103");

    /// <summary>Fills an empty catalog, and leaves one that already has items alone.</summary>
    public static async Task SeedAsync(OrderingDbContext db, CancellationToken cancellationToken = default)
    {
        if (await db.CatalogItems.AnyAsync(cancellationToken))
            return;

        db.CatalogItems.AddRange(
            CatalogItem.Create(StarterPackId, "SKU-100", "Sales Starter Pack", 49.00m),
            CatalogItem.Create(ProLicenseId, "SKU-200", "Sales Pro Seat", 149.00m),
            CatalogItem.Create(EnterpriseSupportId, "SKU-300", "Enterprise Support Add-On", 499.00m));
        await db.SaveChangesAsync(cancellationToken);
    }
}

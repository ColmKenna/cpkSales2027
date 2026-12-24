using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

internal sealed record ProductListItem(int Id, string Name);

/// <summary>Lists and adds brands, suppliers, profiles and attributes. A name is unique in its list, ignoring case.</summary>
internal sealed class ProductListStore(OrderingDbContext db)
{
    // Read in full, not in pages: a product's page offers every entry to choose from.
    public async Task<IReadOnlyList<ProductListItem>> ListAsync(
        ProductListKind kind, CancellationToken cancellationToken = default) =>
        await Entries(kind)
            .OrderBy(entry => entry.NormalizedName)
            .Select(entry => new ProductListItem(entry.Id, entry.Name))
            .ToListAsync(cancellationToken);

    /// <summary>Returns null when the list already has the name.</summary>
    public async Task<ProductListItem?> AddAsync(
        ProductListKind kind, string name, CancellationToken cancellationToken = default)
    {
        string normalized = NameRules.Normalize(name);
        ProductListEntry entry = kind switch
        {
            ProductListKind.Brands => new Brand { Name = name, NormalizedName = normalized },
            ProductListKind.Suppliers => new Supplier { Name = name, NormalizedName = normalized },
            ProductListKind.Profiles => new ProductProfile { Name = name, NormalizedName = normalized },
            ProductListKind.Attributes => new ProductAttribute { Name = name, NormalizedName = normalized },
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        bool added = await db.TryInsertAsync(
            entry,
            () => Entries(kind).AnyAsync(other => other.NormalizedName == normalized, cancellationToken),
            cancellationToken);
        return added ? new ProductListItem(entry.Id, entry.Name) : null;
    }

    private IQueryable<ProductListEntry> Entries(ProductListKind kind) => kind switch
    {
        ProductListKind.Brands => db.Brands,
        ProductListKind.Suppliers => db.Suppliers,
        ProductListKind.Profiles => db.ProductProfiles,
        ProductListKind.Attributes => db.ProductAttributes,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

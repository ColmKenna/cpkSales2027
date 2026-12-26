using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Catalog;

internal sealed record ProductListItem(int Id, string Name, bool IsArchived);

/// <summary>An entry with the number of products that have it. A brand counts as a primary and as an alternative one.</summary>
internal sealed record ProductListSummary(int Id, string Name, bool IsArchived, int ProductCount);

internal enum DeleteListEntryStatus
{
    Deleted,
    NotFound,
    InUse
}

internal readonly record struct DeleteListEntryResult(DeleteListEntryStatus Status, ProductListSummary? Entry = null);

/// <summary>
///     Lists, adds, archives and deletes brands, suppliers, profiles and attributes. A name is unique in its list,
///     ignoring case, among active and archived entries together. Only an entry that no product has can be deleted, and a
///     brand only if no Specialist was ever assigned for it.
/// </summary>
internal sealed class ProductListStore(OrderingDbContext db)
{
    // Read in full, not in pages: a product's page offers every entry to choose from.
    public async Task<IReadOnlyList<ProductListItem>> ListAsync(
        ProductListKind kind, CancellationToken cancellationToken = default) =>
        await Entries(kind)
            .OrderBy(entry => entry.NormalizedName)
            .Select(entry => new ProductListItem(entry.Id, entry.Name, entry.IsArchived))
            .ToListAsync(cancellationToken);

    /// <summary>The same entries as <see cref="ListAsync" />, with how many products have each one.</summary>
    public async Task<IReadOnlyList<ProductListSummary>> SummarizeAsync(
        ProductListKind kind, CancellationToken cancellationToken = default) =>
        await Summaries(kind, Entries(kind).OrderBy(entry => entry.NormalizedName)).ToListAsync(cancellationToken);

    /// <summary>Returns null when the list already has the name.</summary>
    public async Task<ProductListSummary?> AddAsync(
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
        return added ? new ProductListSummary(entry.Id, entry.Name, entry.IsArchived, 0) : null;
    }

    /// <summary>
    ///     Archives an entry or makes it active again. Repeating either changes nothing. Returns null when the list
    ///     has no such entry.
    /// </summary>
    public async Task<ProductListSummary?> SetArchivedAsync(
        ProductListKind kind, int entryId, bool isArchived, CancellationToken cancellationToken = default)
    {
        await Entries(kind)
            .Where(entry => entry.Id == entryId)
            .ExecuteUpdateAsync(entry => entry.SetProperty(e => e.IsArchived, isArchived), cancellationToken);
        return await FindAsync(kind, entryId, cancellationToken);
    }

    public async Task<DeleteListEntryResult> DeleteAsync(
        ProductListKind kind, int entryId, CancellationToken cancellationToken = default)
    {
        // A product's links that this context still tracks would fail here, before the foreign keys can decide.
        db.ChangeTracker.Clear();
        ProductListEntry? entry = await Entries(kind).SingleOrDefaultAsync(e => e.Id == entryId, cancellationToken);
        if (entry is null)
            return new DeleteListEntryResult(DeleteListEntryStatus.NotFound);

        db.Remove(entry);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return new DeleteListEntryResult(
                DeleteListEntryStatus.Deleted, new ProductListSummary(entry.Id, entry.Name, entry.IsArchived, 0));
        }
        catch (DbUpdateException exception)
        {
            db.ChangeTracker.Clear();
            if (exception is DbUpdateConcurrencyException)
                return new DeleteListEntryResult(DeleteListEntryStatus.NotFound);

            // The foreign keys decide, so a product or Specialist that starts using the entry at the same moment is not missed.
            if (await FindAsync(kind, entryId, cancellationToken) is { ProductCount: > 0 } ||
                (kind == ProductListKind.Brands &&
                 await db.SpecialistScopeGroups.AnyAsync(group => group.BrandId == entryId, cancellationToken)))
                return new DeleteListEntryResult(DeleteListEntryStatus.InUse);
            throw;
        }
    }

    private Task<ProductListSummary?> FindAsync(
        ProductListKind kind, int entryId, CancellationToken cancellationToken) =>
        Summaries(kind, Entries(kind).Where(entry => entry.Id == entryId)).SingleOrDefaultAsync(cancellationToken);

    private IQueryable<ProductListSummary> Summaries(ProductListKind kind, IQueryable<ProductListEntry> entries) =>
        kind switch
        {
            // BrandRules keeps a product's primary brand out of its alternatives, so no product counts twice.
            ProductListKind.Brands => entries.Select(entry => new ProductListSummary(
                entry.Id, entry.Name, entry.IsArchived,
                db.CatalogItems.Count(item => item.PrimaryBrandId == entry.Id) +
                db.AlternativeBrands.Count(link => link.BrandId == entry.Id))),
            ProductListKind.Suppliers => entries.Select(entry => new ProductListSummary(
                entry.Id, entry.Name, entry.IsArchived,
                db.CatalogItems.Count(item => item.SupplierId == entry.Id))),
            ProductListKind.Profiles => entries.Select(entry => new ProductListSummary(
                entry.Id, entry.Name, entry.IsArchived,
                db.CatalogItems.Count(item => item.ProfileId == entry.Id))),
            ProductListKind.Attributes => entries.Select(entry => new ProductListSummary(
                entry.Id, entry.Name, entry.IsArchived,
                db.ProductAttributeLinks.Count(link => link.AttributeId == entry.Id))),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

    private IQueryable<ProductListEntry> Entries(ProductListKind kind) => kind switch
    {
        ProductListKind.Brands => db.Brands,
        ProductListKind.Suppliers => db.Suppliers,
        ProductListKind.Profiles => db.ProductProfiles,
        ProductListKind.Attributes => db.ProductAttributes,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

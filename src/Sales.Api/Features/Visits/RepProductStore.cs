using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Visits;

internal sealed record RepProduct(Guid Id, string Sku, string Name);

/// <summary>The first products that match a search. HasMore says that others match too.</summary>
internal sealed record RepProductMatches(IReadOnlyList<RepProduct> Items, bool HasMore);

/// <summary>Finds products for a rep. Restricted products that the rep has no permission for are never included.</summary>
internal sealed class RepProductStore(OrderingDbContext db)
{
    public const int SearchLimit = 20;

    /// <summary>The products that the rep may see now: unrestricted ones, and those they have active permission for.</summary>
    public IQueryable<CatalogItem> VisibleTo(string repId) =>
        db.CatalogItems.AsNoTracking().Where(item => item.RestrictionGroupId == null ||
            db.RestrictionPermissions.Any(p => p.RepId == repId && p.RestrictionGroupId == item.RestrictionGroupId &&
                p.IsActive && !p.RestrictionGroup.IsArchived));

    /// <summary>Lists products whose name and code together contain every word of the search, by name.</summary>
    public async Task<RepProductMatches> SearchAsync(
        string repId, string search, CancellationToken cancellationToken = default)
    {
        IQueryable<CatalogItem> products = VisibleTo(repId);

        // A code is stored in upper case already.
        foreach (string word in NameRules.SplitWords(search))
            products = products.Where(item => item.Name.ToUpper().Contains(word) || item.Sku.Contains(word));

        List<RepProduct> rows = await products
            .OrderBy(item => item.Name)
            .ThenBy(item => item.Sku)
            .Take(SearchLimit + 1)
            .Select(item => new RepProduct(item.Id, item.Sku, item.Name))
            .ToListAsync(cancellationToken);
        bool hasMore = CursorPagination.TrimLookahead(rows, SearchLimit);
        return new RepProductMatches(rows, hasMore);
    }

    /// <summary>Reads the products with these ids. It leaves out any that the rep may not see now.</summary>
    public async Task<IReadOnlyList<RepProduct>> ReadAsync(
        string repId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default) =>
        await VisibleTo(repId)
            .Where(item => productIds.Contains(item.Id))
            .Select(item => new RepProduct(item.Id, item.Sku, item.Name))
            .ToListAsync(cancellationToken);
}

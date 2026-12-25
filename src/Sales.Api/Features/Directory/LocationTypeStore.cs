using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Directory;

internal sealed record LocationTypeSummary(int Id, string Name, int LocationCount);

/// <summary>Lists and adds Location Types. A name is unique, ignoring case.</summary>
internal sealed class LocationTypeStore(OrderingDbContext db)
{
    // Read in full, not in pages: there are only as many as there are kinds of shop.
    public async Task<IReadOnlyList<LocationTypeSummary>> ListAsync(CancellationToken cancellationToken = default) =>
        await db.LocationTypes.AsNoTracking()
            .OrderBy(type => type.NormalizedName)
            .Select(type => new LocationTypeSummary(
                type.Id, type.Name, db.Locations.Count(location => location.TypeId == type.Id)))
            .ToListAsync(cancellationToken);

    /// <summary>Returns null when another type already has the name.</summary>
    public async Task<LocationTypeSummary?> AddAsync(string name, CancellationToken cancellationToken = default)
    {
        var type = new LocationType { Name = name, NormalizedName = NameRules.Normalize(name) };
        bool added = await db.TryInsertAsync(
            type,
            () => db.LocationTypes.AnyAsync(t => t.NormalizedName == type.NormalizedName, cancellationToken),
            cancellationToken);
        return added ? new LocationTypeSummary(type.Id, name, 0) : null;
    }
}

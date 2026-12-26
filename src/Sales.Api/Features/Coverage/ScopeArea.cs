using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Coverage;

/// <summary>A region, county or town by name. Within is what it is in, or null for a region.</summary>
internal sealed record ScopeArea(CoverageLevel Level, int Id, string Name, string? Within);

internal static class ScopeAreas
{
    /// <summary>Reads the regions, each followed by its counties. There are few enough to choose from in one list.</summary>
    public static async Task<IReadOnlyList<ScopeArea>> ReadScopeAreasAsync(
        this OrderingDbContext db, CancellationToken cancellationToken)
    {
        List<ScopeArea> regions = await db.Regions.AsNoTracking()
            .OrderBy(region => region.NormalizedName)
            .Select(region => new ScopeArea(CoverageLevel.Region, region.Id, region.Name, null))
            .ToListAsync(cancellationToken);
        ILookup<int, ScopeArea> counties = (await db.Counties.AsNoTracking()
                .OrderBy(county => county.NormalizedName)
                .Select(county => new
                {
                    county.RegionId,
                    Area = new ScopeArea(CoverageLevel.County, county.Id, county.Name, county.Region.Name)
                })
                .ToListAsync(cancellationToken))
            .ToLookup(county => county.RegionId, county => county.Area);
        return [.. regions.SelectMany(region => counties[region.Id].Prepend(region))];
    }
}

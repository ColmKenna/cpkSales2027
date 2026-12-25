using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Coverage;

/// <param name="Areas">The regions, each followed by its counties.</param>
/// <param name="Chosen">Those that the manager looks after. A region stands for all its counties.</param>
internal sealed record ManagedAreaChoices(IReadOnlyList<ScopeArea> Areas, IReadOnlyList<PlaceKey> Chosen);

/// <summary>Keeps which regions and counties each Sales Manager looks after. They choose these themselves.</summary>
internal sealed class ManagedAreaStore(OrderingDbContext db)
{
    public async Task<ManagedAreaChoices> ReadChoicesAsync(
        string managerId, CancellationToken cancellationToken = default)
    {
        List<PlaceKey> chosen = await db.ManagedAreas.AsNoTracking()
            .Where(area => area.ManagerId == managerId)
            .Select(area => area.RegionId != null
                ? new PlaceKey(CoverageLevel.Region, area.RegionId.Value)
                : new PlaceKey(CoverageLevel.County, area.CountyId!.Value))
            .ToListAsync(cancellationToken);
        return new ManagedAreaChoices(await db.ReadScopeAreasAsync(cancellationToken), chosen);
    }

    /// <summary>
    ///     Replaces what a manager looks after. A county whose region is chosen too is left out, because the region has it
    ///     already. Returns false, and changes nothing, when a place is not an existing region or county.
    /// </summary>
    public async Task<bool> SetAsync(
        string managerId, IReadOnlyCollection<PlaceKey> places, CancellationToken cancellationToken = default)
    {
        int[] regionIds = IdsAt(CoverageLevel.Region), countyIds = IdsAt(CoverageLevel.County);
        if (places.Any(place => place.Level is not (CoverageLevel.Region or CoverageLevel.County)))
            return false;

        // Neither is ever deleted, so this can be read before the change.
        int regions = await db.Regions.CountAsync(region => regionIds.Contains(region.Id), cancellationToken);
        var counties = await db.Counties.AsNoTracking()
            .Where(county => countyIds.Contains(county.Id))
            .Select(county => new { county.Id, county.RegionId })
            .ToListAsync(cancellationToken);
        if (regions != regionIds.Length || counties.Count != countyIds.Length)
            return false;

        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            await db.ManagedAreas.Where(area => area.ManagerId == managerId).ExecuteDeleteAsync(cancellation);
            db.ManagedAreas.AddRange(
                regionIds.Select(id => new ManagedArea { ManagerId = managerId, RegionId = id }));
            db.ManagedAreas.AddRange(counties
                .Where(county => !regionIds.Contains(county.RegionId))
                .Select(county => new ManagedArea { ManagerId = managerId, CountyId = county.Id }));
            await db.SaveChangesAsync(cancellation);
            return true;
        }, cancellationToken);

        int[] IdsAt(CoverageLevel level) =>
            [.. places.Where(place => place.Level == level).Select(place => place.Id).Distinct()];
    }

    /// <summary>Lists what a manager looks after by name. Empty until they choose.</summary>
    public async Task<IReadOnlyList<ScopeArea>> ListAsync(
        string managerId, CancellationToken cancellationToken = default)
    {
        List<ScopeArea> areas = await db.ManagedAreas.AsNoTracking()
            .Where(area => area.ManagerId == managerId)
            .Select(area => area.RegionId != null
                ? new ScopeArea(CoverageLevel.Region, area.RegionId.Value, area.Region!.Name, null)
                : new ScopeArea(CoverageLevel.County, area.CountyId!.Value, area.County!.Name, area.County.Region.Name))
            .ToListAsync(cancellationToken);
        return
        [
            .. areas.OrderBy(area => area.Level)
                .ThenBy(area => area.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(area => area.Within, StringComparer.CurrentCultureIgnoreCase)
        ];
    }

    /// <summary>Keeps the locations in what a manager looks after, wherever their town is now.</summary>
    public IQueryable<Location> In(string managerId, IQueryable<Location> locations)
    {
        IQueryable<ManagedArea> areas = db.ManagedAreas.AsNoTracking().Where(area => area.ManagerId == managerId);
        return locations.Where(l => areas.Any(area =>
            area.CountyId == l.Town.CountyId || area.RegionId == l.Town.County.RegionId));
    }
}

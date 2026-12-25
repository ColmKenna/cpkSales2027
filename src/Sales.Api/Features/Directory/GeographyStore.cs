using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Directory;

internal sealed record Place(int Id, string Name);

internal sealed record TownSummary(int Id, string Name, string County, string Region);

/// <summary>A town with the ids of what it is in, and its position if Head Office has set one.</summary>
internal sealed record TownDetails(TownSummary Town, int RegionId, int CountyId, GeoPosition? Position);

/// <summary>The first towns whose names start with the text searched for, and whether there are others.</summary>
internal sealed record TownMatches(IReadOnlyList<TownSummary> Items, bool HasMore);

/// <summary>
///     The places directly under a region, a county or neither, with the parents that lead to them.
/// </summary>
internal sealed record GeographyPage(Place? Region, Place? County, IReadOnlyList<Place> Items, string? Next);

internal enum AddPlaceStatus
{
    Added,
    ParentNotFound,
    DuplicateName
}

internal readonly record struct AddPlaceResult(AddPlaceStatus Status, Place? Place = null);

/// <summary>
///     Lists and adds regions, counties and towns. Names are unique within their parent, ignoring case.
/// </summary>
internal sealed class GeographyStore(OrderingDbContext db)
{
    /// <summary>Returns null when the parents do not exist or do not belong together.</summary>
    public async Task<GeographyPage?> ListAsync(
        int? regionId, int? countyId, string? after, CancellationToken cancellationToken = default)
    {
        if (await FindParentsAsync(regionId, countyId, cancellationToken) is not { } parents)
            return null;

        // The normalised name is unique within each parent, so it is also a stable paging key.
        IQueryable<PlaceRow> children = ChildrenOf(regionId, countyId);
        if (!string.IsNullOrEmpty(after))
            children = children.Where(child => string.Compare(child.NormalizedName, after) > 0);

        const int limit = CursorPagination.DefaultPageLimit;
        List<PlaceRow> rows = await children
            .OrderBy(child => child.NormalizedName)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);
        string? next = CursorPagination.TrimLookahead(rows, limit) ? rows[^1].NormalizedName : null;

        return new GeographyPage(
            parents.Region, parents.County, rows.ConvertAll(row => new Place(row.Id, row.Name)), next);
    }

    public async Task<AddPlaceResult> AddAsync(
        string name, int? regionId, int? countyId, CancellationToken cancellationToken = default)
    {
        if (await FindParentsAsync(regionId, countyId, cancellationToken) is null)
            return new AddPlaceResult(AddPlaceStatus.ParentNotFound);

        string normalizedName = NameRules.Normalize(name);
        IPlace place = CreatePlace(name, normalizedName, regionId, countyId);
        bool added = await db.TryInsertAsync(
            place,
            () => ChildrenOf(regionId, countyId)
                .AnyAsync(sibling => sibling.NormalizedName == normalizedName, cancellationToken),
            cancellationToken);

        return added
            ? new AddPlaceResult(AddPlaceStatus.Added, new Place(place.Id, place.Name))
            : new AddPlaceResult(AddPlaceStatus.DuplicateName);
    }

    /// <summary>Finds towns in any county by the start of their name, ignoring case.</summary>
    public async Task<TownMatches> FindTownsAsync(string startsWith, CancellationToken cancellationToken = default)
    {
        string prefix = NameRules.Normalize(startsWith);
        const int limit = CursorPagination.DefaultPageLimit;
        List<TownSummary> towns = await db.Towns.AsNoTracking()
            .Where(t => t.NormalizedName.StartsWith(prefix))
            .OrderBy(t => t.NormalizedName)
            .ThenBy(t => t.County.NormalizedName)
            .ThenBy(t => t.Id)
            .Take(limit + 1)
            .Select(t => new TownSummary(t.Id, t.Name, t.County.Name, t.County.Region.Name))
            .ToListAsync(cancellationToken);

        bool hasMore = CursorPagination.TrimLookahead(towns, limit);
        return new TownMatches(towns, hasMore);
    }

    /// <summary>Returns null when there is no such town.</summary>
    public async Task<TownDetails?> FindTownAsync(int townId, CancellationToken cancellationToken = default)
    {
        Town? town = await db.Towns.AsNoTracking()
            .Include(t => t.County.Region)
            .SingleOrDefaultAsync(t => t.Id == townId, cancellationToken);
        return town is null
            ? null
            : new TownDetails(
                new TownSummary(town.Id, town.Name, town.County.Name, town.County.Region.Name),
                town.County.RegionId,
                town.CountyId,
                town.Position);
    }

    /// <summary>Sets where a town is, or that nobody knows. Returns null when there is no such town.</summary>
    public async Task<TownDetails?> SetTownPositionAsync(
        int townId, GeoPosition? position, CancellationToken cancellationToken = default)
    {
        if (await db.Towns.SingleOrDefaultAsync(t => t.Id == townId, cancellationToken) is not { } town)
            return null;

        town.Position = position;
        await db.SaveChangesAsync(cancellationToken);
        return await FindTownAsync(townId, cancellationToken);
    }

    private async Task<Parents?> FindParentsAsync(int? regionId, int? countyId, CancellationToken cancellationToken)
    {
        if (countyId.HasValue)
            return await db.Counties.AsNoTracking()
                .Where(c => c.Id == countyId && c.RegionId == regionId)
                .Select(c => new Parents(new Place(c.RegionId, c.Region.Name), new Place(c.Id, c.Name)))
                .SingleOrDefaultAsync(cancellationToken);

        if (regionId.HasValue)
            return await db.Regions.AsNoTracking()
                .Where(r => r.Id == regionId)
                .Select(r => new Parents(new Place(r.Id, r.Name), null))
                .SingleOrDefaultAsync(cancellationToken);

        return new Parents(null, null);
    }

    private IQueryable<PlaceRow> ChildrenOf(int? regionId, int? countyId)
    {
        if (countyId.HasValue)
            return db.Towns.AsNoTracking().Where(t => t.CountyId == countyId)
                .Select(t => new PlaceRow { Id = t.Id, Name = t.Name, NormalizedName = t.NormalizedName });

        if (regionId.HasValue)
            return db.Counties.AsNoTracking().Where(c => c.RegionId == regionId)
                .Select(c => new PlaceRow { Id = c.Id, Name = c.Name, NormalizedName = c.NormalizedName });

        return db.Regions.AsNoTracking()
            .Select(r => new PlaceRow { Id = r.Id, Name = r.Name, NormalizedName = r.NormalizedName });
    }

    private static IPlace CreatePlace(string name, string normalizedName, int? regionId, int? countyId)
    {
        if (countyId is { } county)
            return new Town { CountyId = county, Name = name, NormalizedName = normalizedName };

        if (regionId is { } region)
            return new County { RegionId = region, Name = name, NormalizedName = normalizedName };

        return new Region { Name = name, NormalizedName = normalizedName };
    }

    private sealed record Parents(Place? Region, Place? County);

    // Set through properties, not a constructor, so that EF Core can filter and sort on the projection.
    private sealed class PlaceRow
    {
        public required int Id { get; init; }
        public required string Name { get; init; }
        public required string NormalizedName { get; init; }
    }
}

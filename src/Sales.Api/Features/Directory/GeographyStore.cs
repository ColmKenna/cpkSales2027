using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Directory;

/// <param name="IsArchived">Only a town can be archived.</param>
internal sealed record Place(int Id, string Name, bool IsArchived = false);

internal sealed record TownSummary(int Id, string Name, string County, string Region);

/// <summary>A town with the ids of what it is in, and its position if Head Office has set one.</summary>
/// <param name="CanDelete">
///     Whether nothing depends on the town. A town that a rep has ever been assigned to is kept for the history, and
///     one with a prospect for the prospect.
/// </param>
internal sealed record TownDetails(
    TownSummary Town,
    int RegionId,
    int CountyId,
    GeoPosition? Position,
    bool IsArchived,
    int LocationCount,
    bool CanDelete);

internal enum DeleteTownStatus
{
    Deleted,
    NotFound,
    InUse
}

internal readonly record struct DeleteTownResult(DeleteTownStatus Status, TownDetails? Town = null);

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
///     Lists and adds regions, counties and towns, and archives or deletes towns. Names are unique within their
///     parent, ignoring case, among active and archived ones together.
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
            parents.Region, parents.County, rows.ConvertAll(row => new Place(row.Id, row.Name, row.IsArchived)), next);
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

    /// <summary>Finds towns that a new location can be in, in any county, by the start of their name, ignoring case.</summary>
    public async Task<TownMatches> FindTownsAsync(string startsWith, CancellationToken cancellationToken = default)
    {
        string prefix = NameRules.Normalize(startsWith);
        return await MatchAsync(db.Towns.Where(t => t.NormalizedName.StartsWith(prefix)), cancellationToken);
    }

    /// <summary>
    ///     Finds the towns, in any county, that a text ends with the name of, such as "New chemist, Main Street Arklow".
    /// </summary>
    public Task<TownMatches> FindTownsEndingAsync(string text, CancellationToken cancellationToken = default)
    {
        string normalized = NameRules.Normalize(text).TrimEnd('.', ' ');
        return MatchAsync(db.Towns.Where(t => normalized.EndsWith(" " + t.NormalizedName)), cancellationToken);
    }

    /// <summary>Lists every active town, by name.</summary>
    public async Task<IReadOnlyList<TownSummary>> ReadTownsAsync(CancellationToken cancellationToken = default) =>
        await InListOrder(db.Towns.AsNoTracking().Where(t => !t.IsArchived))
            .Select(DirectoryProjections.ToTownSummary)
            .ToListAsync(cancellationToken);

    private static IQueryable<Town> InListOrder(IQueryable<Town> towns) =>
        towns.OrderBy(t => t.NormalizedName).ThenBy(t => t.County.NormalizedName).ThenBy(t => t.Id);

    private static async Task<TownMatches> MatchAsync(IQueryable<Town> matching, CancellationToken cancellationToken)
    {
        const int limit = CursorPagination.DefaultPageLimit;
        List<TownSummary> towns = await InListOrder(matching.AsNoTracking().Where(t => !t.IsArchived))
            .Take(limit + 1)
            .Select(DirectoryProjections.ToTownSummary)
            .ToListAsync(cancellationToken);

        bool hasMore = CursorPagination.TrimLookahead(towns, limit);
        return new TownMatches(towns, hasMore);
    }

    /// <summary>Returns null when there is no such town.</summary>
    public async Task<TownDetails?> FindTownAsync(int townId, CancellationToken cancellationToken = default)
    {
        var found = await db.Towns.AsNoTracking()
            .Where(t => t.Id == townId)
            .Select(t => new
            {
                Town = t,
                t.County,
                t.County.Region,
                LocationCount = db.Locations.Count(l => l.TownId == t.Id),
                IsInHistory = db.TerritoryAssignments.Any(a => a.TownId == t.Id) ||
                    db.SpecialistScopeGroups.Any(group => group.TownId == t.Id),
                HasProspects = db.Prospects.Any(p => p.TownId == t.Id)
            })
            .SingleOrDefaultAsync(cancellationToken);
        return found is null
            ? null
            : new TownDetails(
                new TownSummary(found.Town.Id, found.Town.Name, found.County.Name, found.Region.Name),
                found.Region.Id,
                found.County.Id,
                found.Town.Position,
                found.Town.IsArchived,
                found.LocationCount,
                CanDelete: found is { LocationCount: 0, IsInHistory: false, HasProspects: false });
    }

    /// <summary>
    ///     Archives a town or makes it active again. Repeating either changes nothing. Returns null when there is no
    ///     such town.
    /// </summary>
    public async Task<TownDetails?> SetTownArchivedAsync(
        int townId, bool isArchived, CancellationToken cancellationToken = default)
    {
        await db.Towns.Where(t => t.Id == townId)
            .ExecuteUpdateAsync(town => town.SetProperty(t => t.IsArchived, isArchived), cancellationToken);
        return await FindTownAsync(townId, cancellationToken);
    }

    /// <summary>Deletes a town that nothing depends on.</summary>
    public async Task<DeleteTownResult> DeleteTownAsync(int townId, CancellationToken cancellationToken = default)
    {
        // Locations that this context still tracks would fail here, before the foreign keys can decide.
        db.ChangeTracker.Clear();
        if (await FindTownAsync(townId, cancellationToken) is not { } details)
            return new DeleteTownResult(DeleteTownStatus.NotFound);
        if (!details.CanDelete)
            return new DeleteTownResult(DeleteTownStatus.InUse);

        if (await db.Towns.SingleOrDefaultAsync(t => t.Id == townId, cancellationToken) is not { } town)
            return new DeleteTownResult(DeleteTownStatus.NotFound);

        db.Remove(town);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return new DeleteTownResult(DeleteTownStatus.Deleted, details);
        }
        catch (DbUpdateException exception)
        {
            db.ChangeTracker.Clear();
            if (exception is DbUpdateConcurrencyException)
                return new DeleteTownResult(DeleteTownStatus.NotFound);

            // The foreign keys decide, so a location that is added at the same moment is not missed.
            if (await FindTownAsync(townId, cancellationToken) is { CanDelete: false })
                return new DeleteTownResult(DeleteTownStatus.InUse);
            throw;
        }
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
                .Select(t => new PlaceRow
                {
                    Id = t.Id, Name = t.Name, NormalizedName = t.NormalizedName, IsArchived = t.IsArchived
                });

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
        public bool IsArchived { get; init; }
    }
}

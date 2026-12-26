using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Coverage;

/// <summary>A town with locations that nobody owns.</summary>
/// <param name="Count">How many open ones there are, also those on another page.</param>
/// <param name="Closed">How many more are closed for good. They are not listed, but assigning the town assigns them too.</param>
/// <param name="Locations">Those on this page.</param>
internal sealed record UnassignedTown(
    TownSummary Town, int Count, int Closed, IReadOnlyList<BatchLocation> Locations);

/// <summary>One page of the locations that nobody owns, by town.</summary>
/// <param name="Area">What the manager looks after. Empty until they choose, and then every location is listed.</param>
/// <param name="InArea">How many there are in that area.</param>
/// <param name="Everywhere">How many there are in all.</param>
/// <param name="Next">The id of the last location shown, or null on the last page.</param>
internal sealed record UnassignedLocationPage(
    IReadOnlyList<ScopeArea> Area, int InArea, int Everywhere, IReadOnlyList<UnassignedTown> Towns, int? Next);

/// <summary>Lists the open locations that nobody owns. It is worked out on each request, so an assigned one leaves at once.</summary>
internal sealed class UnassignedLocationStore(OrderingDbContext db, CoverageStore coverage, ManagedAreaStore areas)
{
    private const int PageLimit = CursorPagination.DefaultPageLimit;

    /// <param name="everywhere">Whether to list those outside the manager's area too.</param>
    /// <param name="afterLocationId">
    ///     The location to continue after. It may have been assigned since, so that assigning the last one on a page does
    ///     not break the next page.
    /// </param>
    /// <returns>Null when the location to continue after does not exist.</returns>
    public async Task<UnassignedLocationPage?> ListAsync(
        string managerId, bool everywhere, int? afterLocationId, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ScopeArea> area = await areas.ListAsync(managerId, cancellationToken);
        IQueryable<Location> all = coverage.Unassigned().NotClosedForGood();
        IQueryable<Location> own = area.Count == 0 ? all : areas.In(managerId, all);
        IQueryable<Location> listed = everywhere ? all : own;
        if (afterLocationId is not null)
        {
            var last = await db.Locations.AsNoTracking()
                .Where(l => l.Id == afterLocationId)
                .Select(l => new { l.NormalizedName, l.TownId, TownName = l.Town.NormalizedName })
                .SingleOrDefaultAsync(cancellationToken);
            if (last is null)
                return null;

            listed = listed.Where(l =>
                string.Compare(l.Town.NormalizedName, last.TownName) > 0 ||
                (l.Town.NormalizedName == last.TownName &&
                 (l.TownId > last.TownId ||
                  (l.TownId == last.TownId &&
                   (string.Compare(l.NormalizedName, last.NormalizedName) > 0 ||
                    (l.NormalizedName == last.NormalizedName && l.Id > afterLocationId))))));
        }

        // Towns in different counties can share a name, so the id keeps the locations of each together.
        List<BatchLocation> rows = await listed
            .OrderBy(l => l.Town.NormalizedName)
            .ThenBy(l => l.TownId)
            .ThenBy(l => l.NormalizedName)
            .ThenBy(l => l.Id)
            .Take(PageLimit + 1)
            .Select(l => new BatchLocation(
                new CustomerSummary(l.CustomerId, l.Customer.Name),
                new LocationSummary(
                    l.Id,
                    l.Name,
                    new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                    false)))
            .ToListAsync(cancellationToken);
        int? next = CursorPagination.TrimLookahead(rows, PageLimit) ? rows[^1].Location.Id : null;

        int[] townIds = [.. rows.Select(row => row.Location.Town.Id).Distinct()];
        Dictionary<int, int> open = await CountByTownAsync(all), withClosed = await CountByTownAsync(coverage.Unassigned());
        int total = await all.CountAsync(cancellationToken);
        return new UnassignedLocationPage(
            area,
            area.Count == 0 ? total : await own.CountAsync(cancellationToken),
            total,
            [
                .. rows.GroupBy(row => row.Location.Town.Id).Select(town =>
                {
                    int count = open.GetValueOrDefault(town.Key);
                    return new UnassignedTown(
                        town.First().Location.Town, count, withClosed.GetValueOrDefault(town.Key) - count, [.. town]);
                })
            ],
            next);

        Task<Dictionary<int, int>> CountByTownAsync(IQueryable<Location> locations) => locations
            .Where(l => townIds.Contains(l.TownId))
            .GroupBy(l => l.TownId)
            .Select(town => new { town.Key, Count = town.Count() })
            .ToDictionaryAsync(town => town.Key, town => town.Count, cancellationToken);
    }
}

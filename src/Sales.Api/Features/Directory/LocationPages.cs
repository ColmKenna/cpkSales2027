using Microsoft.EntityFrameworkCore;

namespace Sales.Api.Features.Directory;

/// <summary>
///     The order that locations are listed in, page by page: by name, then by town and id, because branches often share
///     one name.
/// </summary>
internal static class LocationPages
{
    /// <summary>
    ///     Keeps the locations that come after one, or all of them when there is none to continue after. Returns null
    ///     when that one does not exist.
    /// </summary>
    /// <param name="known">
    ///     Where to look for it. This can hold more than <paramref name="locations" />, for a list that it may have left
    ///     since the reader saw it.
    /// </param>
    public static async Task<IQueryable<Location>?> AfterAsync(
        this IQueryable<Location> locations,
        IQueryable<Location> known,
        int? afterLocationId,
        CancellationToken cancellationToken)
    {
        if (afterLocationId is null)
            return locations;

        var last = await known
            .Where(l => l.Id == afterLocationId)
            .Select(l => new { l.NormalizedName, TownName = l.Town.NormalizedName })
            .SingleOrDefaultAsync(cancellationToken);
        return last is null
            ? null
            : locations.Where(l =>
                string.Compare(l.NormalizedName, last.NormalizedName) > 0 ||
                (l.NormalizedName == last.NormalizedName &&
                 (string.Compare(l.Town.NormalizedName, last.TownName) > 0 ||
                  (l.Town.NormalizedName == last.TownName && l.Id > afterLocationId))));
    }

    public static IOrderedQueryable<Location> InListOrder(this IQueryable<Location> locations) =>
        locations.OrderBy(l => l.NormalizedName).ThenBy(l => l.Town.NormalizedName).ThenBy(l => l.Id);
}

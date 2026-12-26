using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Directory;

/// <summary>
///     A time during which a location was closed for good, until Head Office reopened it. While it lasts, the location
///     takes no new calls or orders. The location is closed now when one of these has not been reopened. The ones that
///     were stay, so that it can be told when the location was closed.
/// </summary>
internal sealed class PermanentClosure
{
    public int Id { get; init; }
    public required int LocationId { get; init; }

    /// <summary>The user at Head Office who closed it.</summary>
    public required string ClosedById { get; init; }

    public required DateTimeOffset ClosedAtUtc { get; init; }

    /// <summary>Who reopened it, or null while it is closed.</summary>
    public string? ReopenedById { get; set; }

    /// <summary>When it was reopened, or null while it is closed.</summary>
    public DateTimeOffset? ReopenedAtUtc { get; set; }
}

internal static class PermanentClosureQueries
{
    public static IQueryable<Location> NotClosedForGood(this IQueryable<Location> locations) =>
        locations.Where(l => !l.PermanentClosures.Any(c => c.ReopenedAtUtc == null));

    public static Task<bool> IsClosedForGoodAsync(
        this OrderingDbContext db, int locationId, CancellationToken cancellationToken) =>
        db.PermanentClosures.AnyAsync(c => c.LocationId == locationId && c.ReopenedAtUtc == null, cancellationToken);
}

using System.Linq.Expressions;

namespace Sales.Api.Features.Directory;

internal static class DirectoryProjections
{
    public static readonly Expression<Func<Town, TownSummary>> ToTownSummary = t => new TownSummary(
        t.Id, t.Name, t.County.Name, t.County.Region.Name);

    public static readonly Expression<Func<Location, LocationSummary>> ToLocationSummary = l => new LocationSummary(
        l.Id,
        l.Name,
        new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
        l.PermanentClosures.Any(c => c.ReopenedAtUtc == null));
}

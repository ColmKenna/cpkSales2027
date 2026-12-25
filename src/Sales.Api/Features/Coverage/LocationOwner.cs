using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Coverage;

/// <summary>A location with the rep who owns it. RepId is null while nobody does.</summary>
internal sealed class LocationOwner
{
    public required Location Location { get; init; }
    public required string? RepId { get; init; }
}

internal static class LocationOwners
{
    /// <summary>
    ///     Every location with who owns it now. The most specific assignment wins, as <see cref="CoverageStore" /> says.
    /// </summary>
    public static IQueryable<LocationOwner> OwnersNow(this OrderingDbContext db)
    {
        IQueryable<TerritoryAssignment> current =
            db.TerritoryAssignments.AsNoTracking().Where(assignment => assignment.EndedAtUtc == null);
        return db.Locations.AsNoTracking().Select(l => new LocationOwner
        {
            Location = l,
            RepId = current.Where(a => a.LocationId == l.Id).Select(a => a.RepId).FirstOrDefault() ??
                current.Where(a => a.TownId == l.TownId).Select(a => a.RepId).FirstOrDefault() ??
                current.Where(a => a.CountyId == l.Town.CountyId).Select(a => a.RepId).FirstOrDefault() ??
                current.Where(a => a.RegionId == l.Town.County.RegionId).Select(a => a.RepId).FirstOrDefault()
        });
    }
}

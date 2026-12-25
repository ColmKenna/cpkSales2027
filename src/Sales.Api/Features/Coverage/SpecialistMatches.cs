using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     A location that a group of a current specialist assignment matches. There can be several for one location and
///     rep. BrandId and Brand are null when the group has no brand.
/// </summary>
internal sealed class SpecialistMatch
{
    public required int LocationId { get; init; }
    public required int AssignmentId { get; init; }
    public required string RepId { get; init; }
    public required string RepName { get; init; }
    public required int? BrandId { get; init; }
    public required string? Brand { get; init; }
}

internal static class SpecialistMatches
{
    /// <summary>
    ///     Matches the current specialist assignments with the locations as they are now, so a location that gets another
    ///     profile or whose town moves to another county gains or loses its specialists at once.
    /// </summary>
    public static IQueryable<SpecialistMatch> SpecialistMatchesNow(this OrderingDbContext db) =>
        from scope in db.SpecialistScopeGroups.AsNoTracking()
        where scope.Assignment.EndedAtUtc == null
        from location in db.Locations.AsNoTracking()
        where (scope.CustomerId == null || scope.CustomerId == location.CustomerId) &&
            (scope.TownId == null || scope.TownId == location.TownId) &&
            (scope.CountyId == null || scope.CountyId == location.Town.CountyId) &&
            (scope.RegionId == null || scope.RegionId == location.Town.County.RegionId) &&
            !scope.Profiles.Any(asked => !db.LocationProfileLinks.Any(link =>
                link.LocationId == location.Id && link.ProfileId == asked.ProfileId))
        select new SpecialistMatch
        {
            LocationId = location.Id,
            AssignmentId = scope.AssignmentId,
            RepId = scope.Assignment.RepId,
            RepName = scope.Assignment.Rep.Name,
            BrandId = scope.BrandId,
            Brand = scope.Brand!.Name
        };

    /// <summary>The locations that a rep is currently attached to as a specialist.</summary>
    public static IQueryable<Location> SpecialistLocations(this OrderingDbContext db, string repId) =>
        from scope in db.SpecialistScopeGroups.AsNoTracking()
        where scope.Assignment.EndedAtUtc == null && scope.Assignment.RepId == repId
        from location in db.Locations.AsNoTracking()
        where (scope.CustomerId == null || scope.CustomerId == location.CustomerId) &&
            (scope.TownId == null || scope.TownId == location.TownId) &&
            (scope.CountyId == null || scope.CountyId == location.Town.CountyId) &&
            (scope.RegionId == null || scope.RegionId == location.Town.County.RegionId) &&
            !scope.Profiles.Any(asked => !db.LocationProfileLinks.Any(link =>
                link.LocationId == location.Id && link.ProfileId == asked.ProfileId))
        select location;
}

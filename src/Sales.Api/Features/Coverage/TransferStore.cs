using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Coverage;

/// <summary>A place that a rep holds, or one inside it that another rep holds.</summary>
/// <param name="Within">What the place is in, such as "Wicklow, Leinster". Null for a region.</param>
/// <param name="Customer">The customer that a location belongs to. Null for other places.</param>
/// <param name="HeldBy">The other rep who holds it, or null when it is part of what the first rep holds.</param>
/// <param name="Locations">How many locations the first rep owns in it.</param>
/// <param name="Parts">
///     A region's counties or a county's towns. Empty for a place that another rep holds.
/// </param>
internal sealed record HeldArea(
    PlaceKey Place,
    string Name,
    string? Within,
    string? Customer,
    string? HeldBy,
    int Locations,
    IReadOnlyList<HeldArea> Parts);

internal sealed record FollowingRegion(int Id, string Name);

/// <param name="Locations">How many locations go to the other rep.</param>
/// <param name="Kept">How many the first rep still owns afterwards.</param>
/// <param name="Areas">What was chosen, without places inside another chosen one.</param>
/// <param name="Regions">The regions that go too, because the last of their counties does.</param>
internal sealed record TransferImpact(
    int Locations, int Kept, IReadOnlyList<HeldArea> Areas, IReadOnlyList<FollowingRegion> Regions)
{
    /// <summary>The open visits that the locations wait for.</summary>
    public MovingVisits Visits { get; init; } = MovingVisits.None;
}

/// <summary>What a manager was shown before confirming a transfer.</summary>
internal sealed record AgreedTransfer(int Locations, int[] RegionIds);

internal enum TransferStatus
{
    Transferred,

    /// <summary>The rep no longer holds a chosen place, or something else would move than was agreed to.</summary>
    ImpactChanged
}

/// <summary>
///     Moves areas from one rep to another. An area takes everything that the first rep owns inside it, however it is
///     assigned, and leaves what other reps own there. An area that is only taken in part stays with the first rep,
///     except that a region goes with the last of its counties.
/// </summary>
internal sealed class TransferStore(OrderingDbContext db, CoverageStore coverage, RepStore reps, TimeProvider timeProvider)
{
    /// <param name="HolderId">The rep assigned to this very place, or null when it follows what it is in.</param>
    private sealed record Area(int Id, string Name, int ParentId, string Within, string? HolderId, string? HolderName);

    private sealed record OwnLocation(int Id, string Name, string Customer, string Within, int TownId, int CountyId, int RegionId);

    private sealed record TownCount(int TownId, int CountyId, int RegionId, int Count);

    /// <summary>
    ///     Everything a rep holds. Counties and towns are the ones assigned to the rep and all of those inside the
    ///     regions and counties assigned to them, whoever holds them. Locations are the ones assigned one by one.
    /// </summary>
    private sealed record Holdings(
        string RepId,
        IReadOnlyList<FollowingRegion> Regions,
        IReadOnlyList<Area> Counties,
        IReadOnlyList<Area> Towns,
        IReadOnlyList<OwnLocation> Locations,
        IReadOnlyList<TownCount> Counts)
    {
        private readonly HashSet<int> _regionIds = [.. Regions.Select(region => region.Id)];

        private readonly HashSet<int> _countyIds =
        [
            .. Counties
                .Where(county => (county.HolderId ?? (Regions.Any(r => r.Id == county.ParentId) ? RepId : null)) == RepId)
                .Select(county => county.Id)
        ];

        public bool IsRegionHeld(int id) => _regionIds.Contains(id);

        public bool IsCountyHeld(int id) => _countyIds.Contains(id);

        public bool IsHeld(Area town) =>
            town.HolderId is null ? IsCountyHeld(town.ParentId) : town.HolderId == RepId;

        public bool IsHeld(PlaceKey place) => place.Level switch
        {
            CoverageLevel.Region => IsRegionHeld(place.Id),
            CoverageLevel.County => IsCountyHeld(place.Id),
            CoverageLevel.Town => Towns.Any(town => town.Id == place.Id && IsHeld(town)),
            _ => Locations.Any(location => location.Id == place.Id)
        };
    }

    /// <param name="Changes">The places that need a new assignment.</param>
    /// <param name="Moving">Finds the locations that go, among those that the first rep owns.</param>
    private sealed record Plan(
        IReadOnlyList<PlaceKey> Changes,
        int Locations,
        IReadOnlyList<FollowingRegion> Regions,
        Expression<Func<Location, bool>> Moving);

    private IQueryable<TerritoryAssignment> Current =>
        db.TerritoryAssignments.AsNoTracking().Where(assignment => assignment.EndedAtUtc == null);

    /// <summary>
    ///     Lists the reps who hold anything. They need not be reps any more, because someone's areas can be
    ///     transferred after they leave. The names are the ones they had when they were last chosen.
    /// </summary>
    public async Task<IReadOnlyList<StaffMember>> ListHoldersAsync(CancellationToken cancellationToken = default) =>
        await db.Reps.AsNoTracking()
            .Where(rep => Current.Any(assignment => assignment.RepId == rep.Id))
            .OrderBy(rep => rep.Name)
            .ThenBy(rep => rep.Id)
            .Select(rep => new StaffMember(rep.Id, rep.Name, null))
            .ToListAsync(cancellationToken);

    /// <summary>
    ///     Lists what a rep holds, each place under the one that it is part of: regions with their counties, counties
    ///     with their towns. A place outside anything else that the rep holds is listed by itself.
    /// </summary>
    public async Task<IReadOnlyList<HeldArea>> ListAreasAsync(
        string repId, CancellationToken cancellationToken = default) =>
        Arrange(await ReadAsync(repId, cancellationToken));

    /// <summary>
    ///     Works out what a transfer would do, without changing anything. Returns null when no place is chosen or the
    ///     rep does not hold one of them.
    /// </summary>
    public async Task<TransferImpact?> PreviewAsync(
        string fromRepId, IReadOnlyCollection<PlaceKey> places, CancellationToken cancellationToken = default)
    {
        Holdings holdings = await ReadAsync(fromRepId, cancellationToken);
        if (MakePlan(holdings, places) is not { } plan)
            return null;

        return new TransferImpact(
            plan.Locations,
            holdings.Counts.Sum(town => town.Count) - plan.Locations,
            [.. FindChosen(Arrange(holdings), places.ToHashSet())],
            plan.Regions)
        {
            Visits = await db.ReadMovingVisitsAsync(
                coverage.OwnedBy(fromRepId).Where(plan.Moving), new BusinessCalendar(timeProvider).Today, cancellationToken)
        };
    }

    /// <summary>
    ///     Transfers the places from this moment and keeps the previous assignments in the history.
    /// </summary>
    /// <param name="agreed">Nothing changes when the transfer would now do something else than this.</param>
    /// <param name="visits">
    ///     Which open visits stay with the rep who has them now. Null when nobody was asked: then only visits that were left
    ///     with a rep before stay.
    /// </param>
    public async Task<TransferStatus> TransferAsync(
        string fromRepId,
        StaffMember to,
        IReadOnlyCollection<PlaceKey> places,
        AgreedTransfer agreed,
        string assignedById,
        VisitChoice? visits = null,
        CancellationToken cancellationToken = default)
    {
        await reps.SaveAsync(to, cancellationToken);

        // Nobody can add a location or assign a rep between measuring the transfer and saving it.
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            if (MakePlan(await ReadAsync(fromRepId, cancellation), places) is not { } plan ||
                plan.Locations != agreed.Locations ||
                !plan.Regions.Select(region => region.Id).ToHashSet().SetEquals(agreed.RegionIds))
                return TransferStatus.ImpactChanged;

            HashSet<PlaceKey> changes = [.. plan.Changes];
            List<TerritoryAssignment> held = await db.TerritoryAssignments
                .Where(a => a.EndedAtUtc == null && a.RepId == fromRepId)
                .ToListAsync(cancellation);
            DateTimeOffset now = timeProvider.GetUtcNow();
            foreach (TerritoryAssignment assignment in held.Where(a => changes.Contains(a.Place())))
                assignment.EndedAtUtc = now;
            db.TerritoryAssignments.AddRange(changes.Select(place =>
                TerritoryAssignment.Start(place, to.Id, assignedById, now)));
            await db.SaveNewOwnersAsync(
                coverage.OwnedBy(fromRepId), new BusinessCalendar(timeProvider).Today, visits, cancellation);
            return TransferStatus.Transferred;
        }, cancellationToken);
    }

    private async Task<Holdings> ReadAsync(string repId, CancellationToken cancellationToken)
    {
        IQueryable<TerritoryAssignment> current = Current;
        IQueryable<TerritoryAssignment> own = current.Where(a => a.RepId == repId);

        List<FollowingRegion> regions = await db.Regions.AsNoTracking()
            .Where(r => own.Any(a => a.RegionId == r.Id))
            .OrderBy(r => r.NormalizedName)
            .Select(r => new FollowingRegion(r.Id, r.Name))
            .ToListAsync(cancellationToken);
        List<Area> counties = await db.Counties.AsNoTracking()
            .Where(c => own.Any(a => a.CountyId == c.Id || a.RegionId == c.RegionId))
            .OrderBy(c => c.NormalizedName)
            .ThenBy(c => c.Id)
            .Select(c => new Area(
                c.Id,
                c.Name,
                c.RegionId,
                c.Region.Name,
                current.Where(a => a.CountyId == c.Id).Select(a => a.RepId).FirstOrDefault(),
                current.Where(a => a.CountyId == c.Id).Select(a => a.Rep.Name).FirstOrDefault()))
            .ToListAsync(cancellationToken);
        List<Area> towns = await db.Towns.AsNoTracking()
            .Where(t => own.Any(a => a.TownId == t.Id || a.CountyId == t.CountyId || a.RegionId == t.County.RegionId))
            .OrderBy(t => t.NormalizedName)
            .ThenBy(t => t.Id)
            .Select(t => new Area(
                t.Id,
                t.Name,
                t.CountyId,
                t.County.Name + ", " + t.County.Region.Name,
                current.Where(a => a.TownId == t.Id).Select(a => a.RepId).FirstOrDefault(),
                current.Where(a => a.TownId == t.Id).Select(a => a.Rep.Name).FirstOrDefault()))
            .ToListAsync(cancellationToken);
        List<OwnLocation> locations = await db.Locations.AsNoTracking()
            .Where(l => own.Any(a => a.LocationId == l.Id))
            .OrderBy(l => l.NormalizedName)
            .ThenBy(l => l.Id)
            .Select(l => new OwnLocation(
                l.Id, l.Name, l.Customer.Name, l.Town.Name + ", " + l.Town.County.Name,
                l.TownId, l.Town.CountyId, l.Town.County.RegionId))
            .ToListAsync(cancellationToken);
        List<TownCount> counts = await coverage.OwnedBy(repId)
            .GroupBy(l => new { l.TownId, l.Town.CountyId, l.Town.County.RegionId })
            .Select(town => new TownCount(town.Key.TownId, town.Key.CountyId, town.Key.RegionId, town.Count()))
            .ToListAsync(cancellationToken);
        return new Holdings(repId, regions, counties, towns, locations, counts);
    }

    private static List<HeldArea> Arrange(Holdings holdings)
    {
        ILookup<int, Area> countiesByRegion = holdings.Counties.ToLookup(county => county.ParentId);
        ILookup<int, Area> townsByCounty = holdings.Towns.ToLookup(town => town.ParentId);
        Dictionary<int, int> byTown = holdings.Counts.ToDictionary(town => town.TownId, town => town.Count);
        ILookup<int, TownCount> byCounty = holdings.Counts.ToLookup(town => town.CountyId);
        ILookup<int, TownCount> byRegion = holdings.Counts.ToLookup(town => town.RegionId);
        HashSet<int> heldTowns = [.. holdings.Towns.Where(holdings.IsHeld).Select(town => town.Id)];

        return
        [
            .. holdings.Regions.Select(region => new HeldArea(
                new PlaceKey(CoverageLevel.Region, region.Id), region.Name, null, null, null,
                byRegion[region.Id].Sum(town => town.Count), [.. countiesByRegion[region.Id].Select(ToCounty)])),
            .. holdings.Counties
                .Where(county => holdings.IsCountyHeld(county.Id) && !holdings.IsRegionHeld(county.ParentId))
                .Select(ToCounty),
            .. holdings.Towns
                .Where(town => heldTowns.Contains(town.Id) && !holdings.IsCountyHeld(town.ParentId))
                .Select(ToTown),
            .. holdings.Locations
                .Where(location => !heldTowns.Contains(location.TownId))
                .Select(location => new HeldArea(
                    new PlaceKey(CoverageLevel.Location, location.Id),
                    location.Name, location.Within, location.Customer, null, 1, []))
        ];

        HeldArea ToCounty(Area county) => holdings.IsCountyHeld(county.Id)
            ? new HeldArea(
                new PlaceKey(CoverageLevel.County, county.Id), county.Name, county.Within, null, null,
                byCounty[county.Id].Sum(town => town.Count), [.. townsByCounty[county.Id].Select(ToTown)])
            : new HeldArea(
                new PlaceKey(CoverageLevel.County, county.Id), county.Name, county.Within, null, county.HolderName,
                byCounty[county.Id].Sum(town => town.Count), []);

        HeldArea ToTown(Area town) => new(
            new PlaceKey(CoverageLevel.Town, town.Id), town.Name, town.Within, null,
            heldTowns.Contains(town.Id) ? null : town.HolderName, byTown.GetValueOrDefault(town.Id), []);
    }

    private static IEnumerable<HeldArea> FindChosen(IEnumerable<HeldArea> areas, HashSet<PlaceKey> places) =>
        areas.SelectMany(area => places.Contains(area.Place) ? [area] : FindChosen(area.Parts, places));

    private readonly record struct MovingScope(
        HashSet<PlaceKey> Chosen, HashSet<int> Regions, HashSet<int> Counties)
    {
        public bool IsInside(int countyId, int? regionId) =>
            Counties.Contains(countyId) || (regionId is { } id && Regions.Contains(id));
    }

    private static Plan? MakePlan(Holdings holdings, IReadOnlyCollection<PlaceKey> places)
    {
        if (places.Count == 0 || !places.All(holdings.IsHeld))
            return null;

        HashSet<PlaceKey> chosen = [.. places];
        HashSet<int> regions = [.. chosen.Where(place => place.Level == CoverageLevel.Region).Select(place => place.Id)];
        List<Area> heldCounties = [.. holdings.Counties.Where(county => holdings.IsCountyHeld(county.Id))];
        List<Area> counties =
        [
            .. heldCounties.Where(county =>
                regions.Contains(county.ParentId) || chosen.Contains(new PlaceKey(CoverageLevel.County, county.Id)))
        ];
        HashSet<int> countyIds = [.. counties.Select(county => county.Id)];
        var scope = new MovingScope(chosen, regions, countyIds);

        // A region goes with the last of the counties that the rep still holds in it.
        List<FollowingRegion> following = FindFollowingRegions(holdings, regions, heldCounties, countyIds);
        HashSet<int> movingRegions = [.. regions, .. following.Select(region => region.Id)];

        List<Area> towns = SelectMovingTowns(holdings, scope);
        HashSet<int> townIds = [.. towns.Select(town => town.Id)];
        List<OwnLocation> locations = SelectMovingLocations(holdings, scope, townIds);
        PlaceKey[] changes = AssignmentsFor(movingRegions, counties, countyIds, towns, locations);
        int[] locationIds = [.. locations.Select(location => location.Id)];
        return new Plan(
            changes,
            CountMovingLocations(holdings, scope, townIds, locations),
            following,
            location => locationIds.Contains(location.Id) || townIds.Contains(location.TownId) ||
                countyIds.Contains(location.Town.CountyId) || regions.Contains(location.Town.County.RegionId));
    }

    // Every county of a held region was read, so one that is missing here is not in a chosen region.
    private static List<Area> SelectMovingTowns(Holdings holdings, MovingScope scope)
    {
        Dictionary<int, int> regionOfCounty = holdings.Counties.ToDictionary(county => county.Id, county => county.ParentId);
        return
        [
            .. holdings.Towns.Where(town => holdings.IsHeld(town) &&
                (scope.Chosen.Contains(new PlaceKey(CoverageLevel.Town, town.Id)) ||
                 scope.IsInside(town.ParentId, regionOfCounty.TryGetValue(town.ParentId, out int region) ? region : null)))
        ];
    }

    private static List<OwnLocation> SelectMovingLocations(
        Holdings holdings, MovingScope scope, HashSet<int> townIds) =>
    [
        .. holdings.Locations.Where(location =>
            scope.Chosen.Contains(new PlaceKey(CoverageLevel.Location, location.Id)) ||
            townIds.Contains(location.TownId) || scope.IsInside(location.CountyId, location.RegionId))
    ];

    private static int CountMovingLocations(
        Holdings holdings, MovingScope scope, HashSet<int> townIds, List<OwnLocation> locations)
    {
        Dictionary<int, int> selectedByTown = locations.CountBy(location => location.TownId).ToDictionary();
        return holdings.Counts.Sum(town => townIds.Contains(town.TownId) || scope.IsInside(town.CountyId, town.RegionId)
            ? town.Count
            : selectedByTown.GetValueOrDefault(town.TownId));
    }

    private static List<FollowingRegion> FindFollowingRegions(
        Holdings holdings, HashSet<int> chosen, List<Area> heldCounties, HashSet<int> movingCounties)
    {
        var heldByRegion = heldCounties.ToLookup(county => county.ParentId);
        return [.. holdings.Regions.Where(region => !chosen.Contains(region.Id) &&
            heldByRegion.Contains(region.Id) && heldByRegion[region.Id].All(county => movingCounties.Contains(county.Id)))];
    }

    // What follows a place that moves as well needs no assignment of its own.
    private static PlaceKey[] AssignmentsFor(
        HashSet<int> movingRegions, List<Area> counties, HashSet<int> countyIds, List<Area> towns,
        List<OwnLocation> locations) =>
    [
        .. movingRegions.Select(id => new PlaceKey(CoverageLevel.Region, id)),
        .. counties.Where(county => county.HolderId is not null || !movingRegions.Contains(county.ParentId))
            .Select(county => new PlaceKey(CoverageLevel.County, county.Id)),
        .. towns.Where(town => town.HolderId is not null || !countyIds.Contains(town.ParentId))
            .Select(town => new PlaceKey(CoverageLevel.Town, town.Id)),
        .. locations.Select(location => new PlaceKey(CoverageLevel.Location, location.Id))
    ];
}

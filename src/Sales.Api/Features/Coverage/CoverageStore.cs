using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Coverage;

/// <summary>Any region, county, town or location.</summary>
internal readonly record struct PlaceKey(CoverageLevel Level, int Id);

/// <summary>A rep and the place whose assignment makes them the owner, such as Aoife via Rathdrum.</summary>
internal sealed record EffectiveOwner(string RepId, string RepName, CoverageLevel ViaLevel, string ViaName);

/// <summary>A place and who owns it. Owner is null while it is unassigned.</summary>
internal sealed record CoveredPlace(CoverageLevel Level, int Id, string Name, string? Customer, EffectiveOwner? Owner);

/// <summary>The places directly under the last one in Path, or every region when Path is empty.</summary>
internal sealed record TerritoryPage(IReadOnlyList<CoveredPlace> Path, IReadOnlyList<CoveredPlace> Items, string? Next);

/// <summary>A number of locations with one owner. RepId and RepName are null when they are unassigned.</summary>
internal sealed record OwnedLocations(string? RepId, string? RepName, int Count)
{
    internal static OwnedLocations[] Combine(IEnumerable<(string? RepId, string? RepName, int Count)> parts) =>
    [
        .. parts.GroupBy(part => part.RepId)
            .Select(group => new OwnedLocations(group.Key, group.First().RepName, group.Sum(part => part.Count)))
            .OrderByDescending(owned => owned.Count)
            .ThenBy(owned => owned.RepName, StringComparer.CurrentCultureIgnoreCase)
    ];
}

/// <summary>
///     What an assignment would do to the locations in a place. Moving ones change owner, and are grouped by
///     who has them now. Unchanged is the number that the chosen rep has already. Excepted ones stay with
///     their owner, because they or their area are assigned more specifically.
/// </summary>
internal sealed record AssignmentImpact(
    IReadOnlyList<OwnedLocations> Moving, int Unchanged, IReadOnlyList<OwnedLocations> Excepted)
{
    /// <summary>The open visits that the moving ones wait for. See <see cref="CoverageStore.ReadMovingVisitsAsync" />.</summary>
    public MovingVisits Visits { get; init; } = MovingVisits.None;
}

/// <summary>Part of what a manager was shown: this many locations move from this rep, or from nobody.</summary>
internal sealed record ExpectedMove(string? RepId, int Count);

internal enum AssignStatus
{
    Assigned,
    PlaceNotFound,
    ImpactChanged
}

/// <summary>Whether a rep owns a location now, only did so before, or never has.</summary>
internal enum RepOwnership
{
    Never,
    Former,
    Current
}

/// <summary>
///     Decides who owns each location, and assigns reps to regions, counties, towns and locations. The most
///     specific assignment wins: the location's own, then its town's, its county's and its region's.
/// </summary>
internal sealed class CoverageStore(
    OrderingDbContext db, GeographyStore geography, RepStore reps, TimeProvider timeProvider)
{
    private const int PageLimit = CursorPagination.DefaultPageLimit;

    private sealed record Holder(string RepId, string RepName);

    private sealed record NamedPlace(PlaceKey Key, string Name, string? Customer = null);

    private IQueryable<TerritoryAssignment> Current =>
        db.TerritoryAssignments.AsNoTracking().Where(assignment => assignment.EndedAtUtc == null);

    /// <summary>The locations that a rep owns now.</summary>
    public IQueryable<Location> OwnedBy(string repId)
    {
        IQueryable<TerritoryAssignment> current = Current;
        IQueryable<TerritoryAssignment> mine = current.Where(a => a.RepId == repId);
        IQueryable<Location> locations = db.Locations.AsNoTracking();
        IQueryable<Town> towns = db.Towns.AsNoTracking();
        IQueryable<County> counties = db.Counties.AsNoTracking();

        IQueryable<Location> byLocation =
            from assignment in mine
            where assignment.LocationId != null
            join location in locations on assignment.LocationId equals (int?)location.Id
            select location;

        IQueryable<Location> byTown =
            from assignment in mine
            where assignment.TownId != null
            join location in locations on assignment.TownId equals (int?)location.TownId
            where !current.Any(other => other.LocationId != null && other.LocationId == location.Id)
            select location;

        IQueryable<Location> byCounty =
            from assignment in mine
            where assignment.CountyId != null
            join town in towns on assignment.CountyId equals (int?)town.CountyId
            where !current.Any(other => other.TownId != null && other.TownId == town.Id)
            join location in locations on town.Id equals location.TownId
            where !current.Any(other => other.LocationId != null && other.LocationId == location.Id)
            select location;

        IQueryable<Location> byRegion =
            from assignment in mine
            where assignment.RegionId != null
            join county in counties on assignment.RegionId equals (int?)county.RegionId
            where !current.Any(other => other.CountyId != null && other.CountyId == county.Id)
            join town in towns on county.Id equals town.CountyId
            where !current.Any(other => other.TownId != null && other.TownId == town.Id)
            join location in locations on town.Id equals location.TownId
            where !current.Any(other => other.LocationId != null && other.LocationId == location.Id)
            select location;

        return byLocation.Concat(byTown).Concat(byCounty).Concat(byRegion);
    }

    /// <summary>
    ///     The locations that a rep may work at now: those they own, those they are a specialist at, those where they cover
    ///     a visit for a rep who is off, those where they finish a visit since the location went to somebody else, and those
    ///     where a manager asked them for a one-off visit.
    /// </summary>
    public IQueryable<Location> AssignedTo(string repId)
    {
        DateOnly today = new BusinessCalendar(timeProvider).Today;
        IQueryable<Location> covered =
            from cover in db.CoversNow(today)
            where cover.RepId == repId
            join location in db.Locations.AsNoTracking() on cover.LocationId equals location.Id
            select location;
        IQueryable<Location> elsewhere =
            from due in db.VisitsElsewhere(repId, today)
            join location in db.Locations.AsNoTracking() on due.LocationId equals location.Id
            select location;
        return OwnedBy(repId).Union(db.SpecialistLocations(repId)).Union(covered).Union(elsewhere);
    }

    /// <summary>
    ///     Whether a rep may work at a location now, which means to see everything recorded there, record calls and take
    ///     orders. A specialist, a covering rep and one who has a visit to make there may do what the owner may.
    /// </summary>
    public Task<bool> IsAssignedAsync(int locationId, string repId, CancellationToken cancellationToken = default) =>
        AssignedTo(repId).AnyAsync(l => l.Id == locationId, cancellationToken);

    /// <summary>The locations that nobody owns now.</summary>
    public IQueryable<Location> Unassigned()
    {
        IQueryable<TerritoryAssignment> current = Current;
        return db.Locations.AsNoTracking().Where(l =>
            !current.Any(a => a.LocationId == l.Id) &&
            !current.Any(a => a.TownId == l.TownId) &&
            !current.Any(a => a.CountyId == l.Town.CountyId) &&
            !current.Any(a => a.RegionId == l.Town.County.RegionId));
    }

    /// <summary>Tells whether a rep owns a location now.</summary>
    public async Task<bool> OwnsAsync(int locationId, string repId, CancellationToken cancellationToken = default)
    {
        IQueryable<TerritoryAssignment> current = Current;
        string? owner = await (
            from l in db.Locations.AsNoTracking()
            where l.Id == locationId
            join loc in current on (int?)l.Id equals loc.LocationId into locGroup
            from loc in locGroup.DefaultIfEmpty()
            join town in current on (int?)l.TownId equals town.TownId into townGroup
            from town in townGroup.DefaultIfEmpty()
            join county in current on (int?)l.Town.CountyId equals county.CountyId into countyGroup
            from county in countyGroup.DefaultIfEmpty()
            join region in current on (int?)l.Town.County.RegionId equals region.RegionId into regionGroup
            from region in regionGroup.DefaultIfEmpty()
            select loc.RepId ?? town.RepId ?? county.RepId ?? region.RepId)
            .SingleOrDefaultAsync(cancellationToken);
        return owner == repId;
    }

    /// <summary>Works out from the assignment history whether a rep owns a location or has ever owned it.</summary>
    public async Task<RepOwnership> ReadOwnershipAsync(
        int locationId, string repId, CancellationToken cancellationToken = default)
    {
        if (await OwnsAsync(locationId, repId, cancellationToken))
            return RepOwnership.Current;

        if (await ReadHistoryAsync(locationId, cancellationToken, requireRepId: repId) is not { } history)
            return RepOwnership.Never;

        List<AssignmentEffect> effects =
            [.. history.Assignments.Where(period => period.RepId == repId).Select(period => period.Effect)];
        return effects.Contains(AssignmentEffect.OwnerNow) ? RepOwnership.Current
            : effects.Contains(AssignmentEffect.OwnerBefore) ? RepOwnership.Former
            : RepOwnership.Never;
    }

    /// <summary>
    ///     Reads who covers a location, why, and every assignment that has reached it. Returns null when it does not
    ///     exist.
    /// </summary>
    public async Task<LocationCoverage?> FindLocationCoverageAsync(
        int locationId, CancellationToken cancellationToken = default) =>
        await FindAsync(new PlaceKey(CoverageLevel.Location, locationId), cancellationToken) is { } path &&
        await ReadHistoryAsync(locationId, cancellationToken) is { } history
            ? new LocationCoverage(path, history)
            : null;

    private sealed record LocationGroup(int TownId, int CountyId, string? RepId, string? RepName, int Count);

    private async Task<LocationHistory?> ReadHistoryAsync(
        int locationId, CancellationToken cancellationToken, string? requireRepId = null)
    {
        var location = await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId)
            .Select(l => new
            {
                l.TownId,
                Area = new TownArea(l.Town.CountyId, l.Town.County.Name, l.Town.County.RegionId)
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (location is null)
            return null;

        List<(TownArea From, DateTimeOffset At)> moves = await ReadTownMovesAsync(location.TownId, cancellationToken);
        int?[] counties = [location.Area.CountyId, .. moves.Select(m => m.From.CountyId)];
        int?[] regions = [location.Area.RegionId, .. moves.Select(m => m.From.RegionId)];
        Expression<Func<TerritoryAssignment, bool>> reaches =
            ReachesLocation(locationId, location.TownId, counties, regions);

        if (requireRepId is not null &&
            !await db.TerritoryAssignments.AsNoTracking().Where(reaches)
                .AnyAsync(a => a.RepId == requireRepId, cancellationToken))
            return null;

        List<AssignmentRow> rows = await db.TerritoryAssignments.AsNoTracking()
            .Where(reaches)
            .ToRows()
            .ToListAsync(cancellationToken);
        return LocationHistory.Create(location.Area, [.. moves], rows);
    }

    // The town can have been in other counties, whose reps owned the location then.
    private async Task<List<(TownArea From, DateTimeOffset At)>> ReadTownMovesAsync(
        int townId, CancellationToken cancellationToken) =>
        (await db.TownMoves.AsNoTracking()
            .Where(m => m.TownId == townId)
            .OrderBy(m => m.MovedAtUtc)
            .ThenBy(m => m.Id)
            .Select(m => new
            {
                m.MovedAtUtc,
                From = new TownArea(m.FromCountyId, m.FromCounty.Name, m.FromCounty.RegionId)
            })
            .ToListAsync(cancellationToken))
        .ConvertAll(m => (m.From, m.MovedAtUtc));

    private static Expression<Func<TerritoryAssignment, bool>> ReachesLocation(
        int locationId, int townId, int?[] counties, int?[] regions) =>
        a => a.LocationId == locationId || a.TownId == townId ||
             counties.Contains(a.CountyId) || regions.Contains(a.RegionId);

    /// <summary>Counts the town's locations that have an assignment of their own, by rep.</summary>
    public async Task<List<OwnedLocations>> CountAssignedInTownAsync(
        int townId, CancellationToken cancellationToken = default)
    {
        var groups = await Current
            .Where(a => a.Location!.TownId == townId)
            .GroupBy(a => new { a.RepId, a.Rep.Name })
            .Select(together => new { together.Key, Count = together.Count() })
            .ToListAsync(cancellationToken);
        return [.. Summarize(groups.Select(group =>
            ((Holder?)new Holder(group.Key.RepId, group.Key.Name), group.Count)))];
    }

    /// <summary>
    ///     Lists regions, a region's counties or a county's towns. Returns null when the parents do not exist
    ///     or do not belong together.
    /// </summary>
    public async Task<TerritoryPage?> ListAsync(
        int? regionId, int? countyId, string? after, CancellationToken cancellationToken = default)
    {
        if (await geography.ListAsync(regionId, countyId, after, cancellationToken) is not { } page)
            return null;

        CoverageLevel level = countyId.HasValue ? CoverageLevel.Town
            : regionId.HasValue ? CoverageLevel.County
            : CoverageLevel.Region;
        List<NamedPlace> path = [];
        if (page.Region is { } region)
            path.Add(new NamedPlace(new PlaceKey(CoverageLevel.Region, region.Id), region.Name));
        if (page.County is { } county)
            path.Add(new NamedPlace(new PlaceKey(CoverageLevel.County, county.Id), county.Name));

        return await CoverAsync(
            path,
            [.. page.Items.Select(place => new NamedPlace(new PlaceKey(level, place.Id), place.Name))],
            page.Next,
            cancellationToken);
    }

    /// <summary>
    ///     Lists a town's locations. Returns null when there is no such town, or when no location in it has
    ///     the id to continue after.
    /// </summary>
    public async Task<TerritoryPage?> ListLocationsAsync(
        int townId, int? afterLocationId, CancellationToken cancellationToken = default)
    {
        if (await FindPathAsync(new PlaceKey(CoverageLevel.Town, townId), cancellationToken) is not { } path)
            return null;

        IQueryable<Location> locations = db.Locations.AsNoTracking().Where(l => l.TownId == townId);
        if (afterLocationId.HasValue)
        {
            string? last = await locations.Where(l => l.Id == afterLocationId).Select(l => l.NormalizedName)
                .SingleOrDefaultAsync(cancellationToken);
            if (last is null)
                return null;

            // Different customers can use one name in a town, so the id decides their order.
            locations = locations.Where(l => string.Compare(l.NormalizedName, last) > 0 ||
                (l.NormalizedName == last && l.Id > afterLocationId));
        }

        var rows = await locations
            .OrderBy(l => l.NormalizedName)
            .ThenBy(l => l.Id)
            .Take(PageLimit + 1)
            .Select(l => new { l.Id, l.Name, Customer = l.Customer.Name })
            .ToListAsync(cancellationToken);
        string? next = CursorPagination.TrimLookahead(rows, PageLimit) ? $"{rows[^1].Id}" : null;

        return await CoverAsync(
            path,
            [.. rows.Select(l => new NamedPlace(new PlaceKey(CoverageLevel.Location, l.Id), l.Name, l.Customer))],
            next,
            cancellationToken);
    }

    /// <summary>
    ///     Finds a place with the ones it is in, from its region down to the place itself. Returns null when it
    ///     does not exist.
    /// </summary>
    public async Task<IReadOnlyList<CoveredPlace>?> FindAsync(
        PlaceKey place, CancellationToken cancellationToken = default) =>
        await FindPathAsync(place, cancellationToken) is { } path
            ? (await CoverAsync(path, [], null, cancellationToken)).Path
            : null;

    /// <summary>
    ///     Works out what assigning the rep would do, without changing anything. Returns null when the place
    ///     does not exist.
    /// </summary>
    public async Task<AssignmentImpact?> PreviewAsync(
        PlaceKey place, string repId, CancellationToken cancellationToken = default)
    {
        if (await FindAsync(place, cancellationToken) is not { } path)
            return null;

        (Dictionary<int, Holder> counties, Dictionary<int, Holder> towns) =
            await ReadSubAreasAsync(place, cancellationToken);
        List<LocationGroup> groups = await ReadLocationGroupsAsync(place, cancellationToken);
        Holder? replaced = path[^1].Owner is { } owner ? new Holder(owner.RepId, owner.RepName) : null;
        return BuildImpact(place, repId, replaced, counties, towns, groups);
    }

    /// <summary>
    ///     Reads the open visits at the locations in a place that follow it, because neither they nor an area around them
    ///     inside the place are assigned more specifically. They all have one owner, who would lose them.
    /// </summary>
    public Task<MovingVisits> ReadMovingVisitsAsync(PlaceKey place, CancellationToken cancellationToken = default)
    {
        IQueryable<TerritoryAssignment> current = Current;
        IQueryable<Location> following = db.Locations.AsNoTracking().Where(IsLocationWithin(place));
        if (place.Level != CoverageLevel.Location)
            following = following.Where(l => !current.Any(a => a.LocationId == l.Id));
        if (place.Level is CoverageLevel.Region or CoverageLevel.County)
            following = following.Where(l => !current.Any(a => a.TownId == l.TownId));
        if (place.Level == CoverageLevel.Region)
            following = following.Where(l => !current.Any(a => a.CountyId == l.Town.CountyId));
        return db.ReadMovingVisitsAsync(following, new BusinessCalendar(timeProvider).Today, cancellationToken);
    }

    // Few enough to read in full: one row for each assigned county and town within the place.
    private async Task<(Dictionary<int, Holder> Counties, Dictionary<int, Holder> Towns)> ReadSubAreasAsync(
        PlaceKey place, CancellationToken cancellationToken)
    {
        var areas = await Current
            .Where(IsAreaWithin(place))
            .Select(a => new { a.CountyId, a.TownId, a.RepId, RepName = a.Rep.Name })
            .ToListAsync(cancellationToken);
        return (
            areas.Where(a => a.CountyId.HasValue)
                .ToDictionary(a => a.CountyId!.Value, a => new Holder(a.RepId, a.RepName)),
            areas.Where(a => a.TownId.HasValue)
                .ToDictionary(a => a.TownId!.Value, a => new Holder(a.RepId, a.RepName)));
    }

    // Counted by the database, because a region can hold thousands of locations.
    private Task<List<LocationGroup>> ReadLocationGroupsAsync(PlaceKey place, CancellationToken cancellationToken) =>
        (from location in db.Locations.AsNoTracking().Where(IsLocationWithin(place))
         join assignment in Current on (int?)location.Id equals assignment.LocationId into own
         from assignment in own.DefaultIfEmpty()
         group location by new
         {
             location.TownId,
             location.Town.CountyId,
             RepId = (string?)assignment.RepId,
             RepName = (string?)assignment.Rep.Name
         }
         into together
         select new LocationGroup(
             together.Key.TownId, together.Key.CountyId, together.Key.RepId, together.Key.RepName, together.Count()))
        .ToListAsync(cancellationToken);

    private static AssignmentImpact BuildImpact(
        PlaceKey place,
        string repId,
        Holder? replaced,
        Dictionary<int, Holder> counties,
        Dictionary<int, Holder> towns,
        List<LocationGroup> groups)
    {
        List<(Holder? Owner, int Count)> covered = [];
        List<(Holder? Owner, int Count)> excepted = [];
        foreach (LocationGroup group in groups)
        {
            // For a single location its own assignment is the one being replaced, not an exception to it.
            Holder? exception = place.Level == CoverageLevel.Location ? null
                : group.RepId is { } ownRepId ? new Holder(ownRepId, group.RepName!)
                : towns.GetValueOrDefault(group.TownId) ?? counties.GetValueOrDefault(group.CountyId);
            if (exception is null)
                covered.Add((replaced, group.Count));
            else
                excepted.Add((exception, group.Count));
        }

        return new AssignmentImpact(
            Summarize(covered.Where(part => part.Owner?.RepId != repId)),
            covered.Where(part => part.Owner?.RepId == repId).Sum(part => part.Count),
            Summarize(excepted));
    }

    /// <summary>
    ///     Assigns a rep to a place from this moment and keeps the previous assignment in the history. Assigning
    ///     the rep who is assigned there already succeeds and adds nothing to the history.
    /// </summary>
    /// <param name="expected">
    ///     The moves that the manager agreed to. Nothing changes when the assignment would now move other locations.
    /// </param>
    /// <param name="visits">
    ///     Which open visits stay with the rep who has them now. Null when nobody was asked: then only visits that were left
    ///     with a rep before stay.
    /// </param>
    public async Task<AssignStatus> AssignAsync(
        PlaceKey place,
        StaffMember rep,
        string assignedById,
        IReadOnlyCollection<ExpectedMove> expected,
        VisitChoice? visits = null,
        CancellationToken cancellationToken = default)
    {
        await reps.SaveAsync(rep, cancellationToken);

        // Nobody can add a location or assign a rep between measuring the assignment and saving it.
        return await db.InSerializableTransactionAsync(
            cancellation => AssignInTransactionAsync(place, rep.Id, assignedById, expected, visits, cancellation),
            cancellationToken);
    }

    /// <summary>
    ///     Does what <see cref="AssignAsync" /> does as part of a larger change. The caller has a serializable transaction,
    ///     and the rep is known already.
    /// </summary>
    public async Task<AssignStatus> AssignInTransactionAsync(
        PlaceKey place,
        string repId,
        string assignedById,
        IReadOnlyCollection<ExpectedMove> expected,
        VisitChoice? visits,
        CancellationToken cancellationToken)
    {
        TerritoryAssignment? current = await db.TerritoryAssignments
            .Where(a => a.EndedAtUtc == null).Where(IsFor(place))
            .SingleOrDefaultAsync(cancellationToken);
        if (current?.RepId == repId)
            return AssignStatus.Assigned;

        if (await PreviewAsync(place, repId, cancellationToken) is not { } impact)
            return AssignStatus.PlaceNotFound;
        if (!impact.Moving.Select(move => new ExpectedMove(move.RepId, move.Count)).ToHashSet().SetEquals(expected))
            return AssignStatus.ImpactChanged;

        DateTimeOffset now = timeProvider.GetUtcNow();
        if (current is not null)
            current.EndedAtUtc = now;
        db.TerritoryAssignments.Add(TerritoryAssignment.Start(place, repId, assignedById, now));
        await db.SaveNewOwnersAsync(
            db.Locations.Where(IsLocationWithin(place)),
            new BusinessCalendar(timeProvider).Today,
            visits,
            cancellationToken);
        return AssignStatus.Assigned;
    }

    private async Task<TerritoryPage> CoverAsync(
        IReadOnlyList<NamedPlace> path,
        IReadOnlyList<NamedPlace> items,
        string? next,
        CancellationToken cancellationToken)
    {
        Dictionary<PlaceKey, Holder> holders = await ReadHoldersAsync([.. path, .. items], cancellationToken);
        List<CoveredPlace> coveredPath = [];
        EffectiveOwner? inherited = null;
        foreach (NamedPlace place in path)
        {
            CoveredPlace covered = Cover(place, inherited);
            coveredPath.Add(covered);
            inherited = covered.Owner;
        }

        return new TerritoryPage(coveredPath, [.. items.Select(place => Cover(place, inherited))], next);

        CoveredPlace Cover(NamedPlace place, EffectiveOwner? above) => new(
            place.Key.Level,
            place.Key.Id,
            place.Name,
            place.Customer,
            holders.TryGetValue(place.Key, out Holder? holder)
                ? new EffectiveOwner(holder.RepId, holder.RepName, place.Key.Level, place.Name)
                : above);
    }

    private async Task<Dictionary<PlaceKey, Holder>> ReadHoldersAsync(
        IReadOnlyList<NamedPlace> places, CancellationToken cancellationToken)
    {
        int?[] regions = IdsAt(CoverageLevel.Region);
        int?[] counties = IdsAt(CoverageLevel.County);
        int?[] towns = IdsAt(CoverageLevel.Town);
        int?[] locations = IdsAt(CoverageLevel.Location);
        var rows = await Current
            .Where(a => regions.Contains(a.RegionId) || counties.Contains(a.CountyId) ||
                towns.Contains(a.TownId) || locations.Contains(a.LocationId))
            .Select(a => new { a.RegionId, a.CountyId, a.TownId, a.LocationId, a.RepId, RepName = a.Rep.Name })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(
            row => TerritoryAssignment.PlaceOf(row.RegionId, row.CountyId, row.TownId, row.LocationId),
            row => new Holder(row.RepId, row.RepName));

        int?[] IdsAt(CoverageLevel level) =>
            [.. places.Where(place => place.Key.Level == level).Select(place => (int?)place.Key.Id)];
    }

    private async Task<IReadOnlyList<NamedPlace>?> FindPathAsync(PlaceKey place, CancellationToken cancellationToken)
    {
        switch (place.Level)
        {
            case CoverageLevel.Region:
                return await db.Regions.AsNoTracking().Where(r => r.Id == place.Id)
                    .Select(r => new[] { new NamedPlace(place, r.Name) })
                    .SingleOrDefaultAsync(cancellationToken);
            case CoverageLevel.County:
                return await db.Counties.AsNoTracking().Where(c => c.Id == place.Id)
                    .Select(c => new[]
                    {
                        new NamedPlace(new PlaceKey(CoverageLevel.Region, c.RegionId), c.Region.Name, null),
                        new NamedPlace(place, c.Name, null)
                    })
                    .SingleOrDefaultAsync(cancellationToken);
            case CoverageLevel.Town:
                return await db.Towns.AsNoTracking().Where(t => t.Id == place.Id)
                    .Select(t => new[]
                    {
                        new NamedPlace(new PlaceKey(CoverageLevel.Region, t.County.RegionId), t.County.Region.Name, null),
                        new NamedPlace(new PlaceKey(CoverageLevel.County, t.CountyId), t.County.Name, null),
                        new NamedPlace(place, t.Name, null)
                    })
                    .SingleOrDefaultAsync(cancellationToken);
            default:
                return await db.Locations.AsNoTracking().Where(l => l.Id == place.Id)
                    .Select(l => new[]
                    {
                        new NamedPlace(
                            new PlaceKey(CoverageLevel.Region, l.Town.County.RegionId), l.Town.County.Region.Name, null),
                        new NamedPlace(new PlaceKey(CoverageLevel.County, l.Town.CountyId), l.Town.County.Name, null),
                        new NamedPlace(new PlaceKey(CoverageLevel.Town, l.TownId), l.Town.Name, null),
                        new NamedPlace(place, l.Name, l.Customer.Name)
                    })
                    .SingleOrDefaultAsync(cancellationToken);
        }
    }

    private static OwnedLocations[] Summarize(IEnumerable<(Holder? Owner, int Count)> parts) =>
        OwnedLocations.Combine(parts.Select(part => (part.Owner?.RepId, part.Owner?.RepName, part.Count)));

    private static Expression<Func<TerritoryAssignment, bool>> IsFor(PlaceKey place)
    {
        int id = place.Id;
        return place.Level switch
        {
            CoverageLevel.Region => a => a.RegionId == id,
            CoverageLevel.County => a => a.CountyId == id,
            CoverageLevel.Town => a => a.TownId == id,
            _ => a => a.LocationId == id
        };
    }

    /// <summary>The assignments of counties and towns that are inside the place, without its own.</summary>
    private static Expression<Func<TerritoryAssignment, bool>> IsAreaWithin(PlaceKey place)
    {
        int id = place.Id;
        return place.Level switch
        {
            CoverageLevel.Region => a => a.County!.RegionId == id || a.Town!.County.RegionId == id,
            CoverageLevel.County => a => a.Town!.CountyId == id,
            _ => a => false
        };
    }

    private static Expression<Func<Location, bool>> IsLocationWithin(PlaceKey place)
    {
        int id = place.Id;
        return place.Level switch
        {
            CoverageLevel.Region => l => l.Town.County.RegionId == id,
            CoverageLevel.County => l => l.Town.CountyId == id,
            CoverageLevel.Town => l => l.TownId == id,
            _ => l => l.Id == id
        };
    }
}

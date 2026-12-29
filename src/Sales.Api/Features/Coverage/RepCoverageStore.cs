using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Coverage;

/// <summary>A rep as a manager chooses one to look at.</summary>
/// <param name="IsCurrent">False for someone who is no longer a rep, and is listed because of their history.</param>
/// <param name="Locations">How many locations they own now.</param>
internal sealed record RepListItem(StaffMember Rep, bool IsCurrent, int Locations);

/// <summary>A region, county or town that is assigned to a rep now.</summary>
/// <param name="ParentId">The region of a county or the county of a town. Null for a region.</param>
/// <param name="Within">What it is in, such as "Wicklow, Leinster". Null for a region.</param>
/// <param name="Locations">Every location in it.</param>
/// <param name="CarvedOut">Those that others own, because they or their area are assigned more specifically.</param>
internal sealed record HeldTerritory(
    PlaceKey Place,
    int? ParentId,
    string Name,
    string? Within,
    DateTimeOffset Since,
    int Locations,
    IReadOnlyList<OwnedLocations> CarvedOut);

[JsonConverter(typeof(JsonStringEnumConverter<CoverageChangeKind>))]
internal enum CoverageChangeKind
{
    Gained,
    Lost,

    /// <summary>A place was assigned to the rep, but no location changed owner because of that.</summary>
    Assigned,

    /// <summary>The assignment of a place to the rep ended, but no location changed owner because of that.</summary>
    Ended
}

/// <summary>Locations that a rep gained from, or lost to, one other person at one moment and for one reason.</summary>
/// <param name="Locations">How many, out of those that exist now. None for the last two kinds.</param>
/// <param name="Other">Who had them before or has them after, or null for nobody.</param>
/// <param name="Level">What was assigned. For a move of a town it is the town. Null for a batch.</param>
/// <param name="Place">Its name, or null for a batch and for several locations that were assigned one by one.</param>
/// <param name="Batch">The batch that was made then, or reversed.</param>
/// <param name="TownMove">Where the town in <paramref name="Place" /> moved, when that is the reason.</param>
internal sealed record CoverageChange(
    DateTimeOffset At,
    CoverageChangeKind Kind,
    int Locations,
    string? Other,
    CoverageLevel? Level,
    string? Place,
    BatchLink? Batch,
    bool IsReversal,
    CountyChange? TownMove);

/// <summary>What a rep holds now, and how that came about.</summary>
/// <param name="Owned">How many locations they own now.</param>
/// <param name="Territories">The regions, then the counties, then the towns.</param>
/// <param name="Assigned">How many locations are assigned to them one by one.</param>
/// <param name="Locations">The first of those.</param>
/// <param name="Changes">The latest changes first.</param>
/// <param name="AllChanges">How many changes there are, also those left out.</param>
internal sealed record RepCoverage(
    int Owned,
    IReadOnlyList<HeldTerritory> Territories,
    int Assigned,
    IReadOnlyList<BatchLocation> Locations,
    IReadOnlyList<RepSpecialist> Specialists,
    IReadOnlyList<CoverageChange> Changes,
    int AllChanges);

/// <summary>Reads coverage from the side of one rep. Nothing here is stored: it all follows from the assignments.</summary>
internal sealed class RepCoverageStore(OrderingDbContext db, SpecialistStore specialists)
{
    /// <summary>How many of the locations that are assigned one by one are listed.</summary>
    public const int LocationLimit = 50;

    /// <summary>How many changes are listed unless all are asked for.</summary>
    public const int ChangeLimit = 50;

    /// <summary>A number of locations in one town with the same owner.</summary>
    private sealed record OwnedInTown(int TownId, int CountyId, int RegionId, string? RepId, string? RepName, int Count);

    private sealed record HistoricTown(int Id, string Name, TownArea Area, int Locations);

    /// <summary>What the locations of one <see cref="CoverageChange" /> have in common.</summary>
    /// <param name="PlaceId">Null for a batch, and for locations that were assigned one by one.</param>
    private sealed record Reason(
        DateTimeOffset At,
        CoverageChangeKind Kind,
        string? OtherId,
        string? Other,
        CoverageLevel? Level,
        int? PlaceId,
        BatchLink? Batch,
        bool IsReversal,
        CountyChange? TownMove);

    private IQueryable<TerritoryAssignment> Current =>
        db.TerritoryAssignments.AsNoTracking().Where(assignment => assignment.EndedAtUtc == null);

    /// <summary>
    ///     Lists the current reps, and everyone else who has ever been assigned to anything, by name. The names of the
    ///     others are the ones they had when they were last chosen.
    /// </summary>
    public async Task<IReadOnlyList<RepListItem>> ListAsync(
        IReadOnlyList<StaffMember> reps, CancellationToken cancellationToken = default)
    {
        Dictionary<string, int> owned = (await CountOwnedAsync(db.Locations.AsNoTracking(), cancellationToken))
            .Where(part => part.RepId is not null)
            .GroupBy(part => part.RepId!, StringComparer.Ordinal)
            .ToDictionary(parts => parts.Key, parts => parts.Sum(part => part.Count), StringComparer.Ordinal);
        HashSet<string> current = reps.Select(rep => rep.Id).ToHashSet(StringComparer.Ordinal);
        List<StaffMember> assigned = await ToMembers(EverAssigned()).ToListAsync(cancellationToken);
        return
        [
            .. reps.Concat(assigned.Where(rep => !current.Contains(rep.Id)))
                .Select(rep => new RepListItem(rep, current.Contains(rep.Id), owned.GetValueOrDefault(rep.Id)))
                .OrderBy(item => item.Rep.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Rep.Id, StringComparer.Ordinal)
        ];
    }

    /// <summary>Finds someone who has ever been assigned to anything, whether or not they are a rep now.</summary>
    public Task<StaffMember?> FindFormerAsync(string repId, CancellationToken cancellationToken = default) =>
        ToMembers(EverAssigned().Where(rep => rep.Id == repId)).SingleOrDefaultAsync(cancellationToken);

    /// <param name="allChanges">Whether to list every change instead of the latest.</param>
    public async Task<RepCoverage> ReadAsync(
        string repId, bool allChanges, CancellationToken cancellationToken = default)
    {
        IQueryable<TerritoryAssignment> held = Current.Where(a => a.RepId == repId);
        List<OwnedInTown> owned = await CountOwnedAsync(
            db.Locations.AsNoTracking().Where(l => held.Any(a =>
                a.LocationId == l.Id || a.TownId == l.TownId || a.CountyId == l.Town.CountyId ||
                a.RegionId == l.Town.County.RegionId)),
            cancellationToken);
        IQueryable<Location> single =
            db.Locations.AsNoTracking().Where(l => held.Any(a => a.LocationId == l.Id));
        List<CoverageChange> changes = await ReadChangesAsync(repId, cancellationToken);
        return new RepCoverage(
            owned.Where(part => part.RepId == repId).Sum(part => part.Count),
            await ReadTerritoriesAsync(repId, held, owned, cancellationToken),
            await single.CountAsync(cancellationToken),
            await single.InListOrder().Take(LocationLimit).ToBatchLocations().ToListAsync(cancellationToken),
            await specialists.ListForRepAsync(repId, cancellationToken),
            allChanges ? changes : [.. changes.Take(ChangeLimit)],
            changes.Count);
    }

    private IQueryable<Rep> EverAssigned() =>
        db.Reps.AsNoTracking()
            .Where(rep => db.TerritoryAssignments.Any(a => a.RepId == rep.Id) ||
                db.SpecialistAssignments.Any(a => a.RepId == rep.Id));

    private static IQueryable<StaffMember> ToMembers(IQueryable<Rep> reps) =>
        reps.Select(rep => new StaffMember(rep.Id, rep.Name, null));

    /// <summary>Counts locations by town and owner. The most specific current assignment decides the owner.</summary>
    private async Task<List<OwnedInTown>> CountOwnedAsync(
        IQueryable<Location> locations, CancellationToken cancellationToken)
    {
        // Few enough to read in full: at most one row for each region, county and town.
        var areas = await Current
            .Where(a => a.LocationId == null)
            .Select(a => new { a.RegionId, a.CountyId, a.TownId, a.RepId, RepName = a.Rep.Name })
            .ToListAsync(cancellationToken);
        var regions = areas.Where(a => a.RegionId.HasValue).ToDictionary(a => a.RegionId!.Value);
        var counties = areas.Where(a => a.CountyId.HasValue).ToDictionary(a => a.CountyId!.Value);
        var towns = areas.Where(a => a.TownId.HasValue).ToDictionary(a => a.TownId!.Value);

        // Counted by the database, because there can be thousands of locations.
        var groups = await (
            from location in locations
            join assignment in Current on (int?)location.Id equals assignment.LocationId into own
            from assignment in own.DefaultIfEmpty()
            group location by new
            {
                location.TownId,
                location.Town.CountyId,
                location.Town.County.RegionId,
                RepId = (string?)assignment.RepId,
                RepName = (string?)assignment.Rep.Name
            }
            into together
            select new { together.Key, Count = together.Count() })
            .ToListAsync(cancellationToken);
        return groups.ConvertAll(group =>
        {
            var area = towns.GetValueOrDefault(group.Key.TownId) ??
                counties.GetValueOrDefault(group.Key.CountyId) ??
                regions.GetValueOrDefault(group.Key.RegionId);
            return new OwnedInTown(
                group.Key.TownId,
                group.Key.CountyId,
                group.Key.RegionId,
                group.Key.RepId ?? area?.RepId,
                group.Key.RepId is null ? area?.RepName : group.Key.RepName,
                group.Count);
        });
    }

    private sealed record HeldAreaRow(
        PlaceKey Place, int? ParentId, string Name, string? Within, DateTimeOffset AssignedAtUtc);

    private static async Task<IReadOnlyList<HeldTerritory>> ReadTerritoriesAsync(
        string repId,
        IQueryable<TerritoryAssignment> held,
        List<OwnedInTown> owned,
        CancellationToken cancellationToken)
    {
        List<HeldAreaRow> areas = await ReadHeldAreasAsync(held, cancellationToken);
        ILookup<int, OwnedInTown> byRegion = owned.ToLookup(part => part.RegionId);
        ILookup<int, OwnedInTown> byCounty = owned.ToLookup(part => part.CountyId);
        ILookup<int, OwnedInTown> byTown = owned.ToLookup(part => part.TownId);
        return
        [
            .. areas
                .OrderBy(area => area.Place.Level)
                .ThenBy(area => area.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(area => area.Place.Id)
                .Select(area => ToHeldTerritory(area, repId, byRegion, byCounty, byTown))
        ];
    }

    private static async Task<List<HeldAreaRow>> ReadHeldAreasAsync(
        IQueryable<TerritoryAssignment> held, CancellationToken cancellationToken)
    {
        var rows = await held
            .Where(a => a.LocationId == null)
            .Select(a => new
            {
                a.RegionId,
                a.CountyId,
                a.TownId,
                TownCountyId = (int?)a.Town!.CountyId,
                CountyRegionId = (int?)a.County!.RegionId,
                TownName = (string?)a.Town!.Name,
                CountyName = (string?)a.County!.Name,
                RegionName = (string?)a.Region!.Name,
                TownCountyName = (string?)a.Town!.County.Name,
                TownRegionName = (string?)a.Town!.County.Region.Name,
                CountyRegionName = (string?)a.County!.Region.Name,
                a.AssignedAtUtc
            })
            .ToListAsync(cancellationToken);
        return rows.ConvertAll(row =>
        {
            PlaceKey place = TerritoryAssignment.PlaceOf(row.RegionId, row.CountyId, row.TownId, null);
            int? parentId = row.TownCountyId ?? row.CountyRegionId;
            string name = row.TownName ?? row.CountyName ?? row.RegionName!;
            string? within = row.TownId is not null ? $"{row.TownCountyName}, {row.TownRegionName}"
                : row.CountyId is not null ? row.CountyRegionName
                : null;
            return new HeldAreaRow(place, parentId, name, within, row.AssignedAtUtc);
        });
    }

    private static HeldTerritory ToHeldTerritory(
        HeldAreaRow area,
        string repId,
        ILookup<int, OwnedInTown> byRegion,
        ILookup<int, OwnedInTown> byCounty,
        ILookup<int, OwnedInTown> byTown)
    {
        IEnumerable<OwnedInTown> inside = area.Place.Level switch
        {
            CoverageLevel.Region => byRegion[area.Place.Id],
            CoverageLevel.County => byCounty[area.Place.Id],
            _ => byTown[area.Place.Id]
        };
        return new HeldTerritory(
            area.Place,
            area.ParentId,
            area.Name,
            area.Within,
            area.AssignedAtUtc,
            inside.Sum(part => part.Count),
            OwnedLocations.Combine(inside.Where(part => part.RepId != repId)
                .Select(part => (part.RepId, part.RepName, part.Count))));
    }

    /// <summary>
    ///     Works out every moment at which the rep gained or lost locations, latest first. That can also be because of
    ///     somebody else's assignment, or because a town moved to another county.
    /// </summary>
    private async Task<List<CoverageChange>> ReadChangesAsync(string repId, CancellationToken cancellationToken)
    {
        List<HistoricTown> towns = await ReadHistoricTownsAsync(repId, cancellationToken);
        int[] townIds = [.. towns.Select(town => town.Id)];
        ILookup<int, (TownArea From, DateTimeOffset At)> moves = await ReadTownMovesAsync(townIds, cancellationToken);
        List<AssignmentRow> rows = await ReadReachingRowsAsync(townIds, cancellationToken);
        ILookup<int, int> assignedLocations = await ReadAssignedLocationsAsync(townIds, cancellationToken);
        ILookup<DateTimeOffset, BatchLink> reversals = await ReadReversalsAsync(cancellationToken);

        var history = new ChangeHistory(repId, rows.ToLookup(PlaceOf), reversals);
        foreach (HistoricTown town in towns)
            history.AddTown(town, [.. moves[town.Id]], [.. assignedLocations[town.Id]]);
        return history.Summarize(rows);
    }

    // Only locations in a place that was once assigned to the rep can ever have been theirs. The town can have
    // been in other counties than it is now.
    private Task<List<HistoricTown>> ReadHistoricTownsAsync(string repId, CancellationToken cancellationToken)
    {
        IQueryable<TerritoryAssignment> own = db.TerritoryAssignments.AsNoTracking().Where(a => a.RepId == repId);
        return db.Towns.AsNoTracking()
            .Where(t =>
                own.Any(a => a.TownId == t.Id || a.CountyId == t.CountyId || a.RegionId == t.County.RegionId) ||
                own.Any(a => a.Location!.TownId == t.Id) ||
                db.TownMoves.Any(m => m.TownId == t.Id &&
                    own.Any(a => a.CountyId == m.FromCountyId || a.RegionId == m.FromCounty.RegionId)))
            .Select(t => new HistoricTown(
                t.Id,
                t.Name,
                new TownArea(t.CountyId, t.County.Name, t.County.RegionId),
                db.Locations.Count(l => l.TownId == t.Id)))
            .ToListAsync(cancellationToken);
    }

    private async Task<ILookup<int, (TownArea From, DateTimeOffset At)>> ReadTownMovesAsync(
        int[] townIds, CancellationToken cancellationToken) =>
        (await db.TownMoves.AsNoTracking()
            .Where(m => townIds.Contains(m.TownId))
            .OrderBy(m => m.MovedAtUtc)
            .ThenBy(m => m.Id)
            .Select(m => new
            {
                m.TownId,
                m.MovedAtUtc,
                From = new TownArea(m.FromCountyId, m.FromCounty.Name, m.FromCounty.RegionId)
            })
            .ToListAsync(cancellationToken))
        .ToLookup(m => m.TownId, m => (m.From, m.MovedAtUtc));

    private Task<List<AssignmentRow>> ReadReachingRowsAsync(int[] townIds, CancellationToken cancellationToken) =>
        db.TerritoryAssignments.AsNoTracking()
            .Where(a => a.RegionId != null || a.CountyId != null ||
                (a.TownId != null && townIds.Contains(a.TownId.Value)) ||
                (a.LocationId != null && townIds.Contains(a.Location!.TownId)))
            .ToRows()
            .ToListAsync(cancellationToken);

    private async Task<ILookup<int, int>> ReadAssignedLocationsAsync(
        int[] townIds, CancellationToken cancellationToken) =>
        (await db.Locations.AsNoTracking()
            .Where(l => townIds.Contains(l.TownId) && db.TerritoryAssignments.Any(a => a.LocationId == l.Id))
            .Select(l => new { l.TownId, l.Id })
            .ToListAsync(cancellationToken))
        .ToLookup(l => l.TownId, l => l.Id);

    // A reversal has the exact moment of the assignments that it ended. There are few, because each is made by hand.
    private async Task<ILookup<DateTimeOffset, BatchLink>> ReadReversalsAsync(CancellationToken cancellationToken) =>
        (await db.BatchReversals.AsNoTracking()
            .Select(r => new { r.ReversedAtUtc, r.BatchId, r.Batch.Name })
            .ToListAsync(cancellationToken))
        .ToLookup(r => r.ReversedAtUtc, r => new BatchLink(r.BatchId, r.Name));

    private sealed class ChangeHistory(
        string repId, ILookup<PlaceKey, AssignmentRow> rowsByPlace, ILookup<DateTimeOffset, BatchLink> reversals)
    {
        private readonly Dictionary<Reason, (int Count, string? Place)> _found = [];

        // An assignment can begin or end without changing who owns a location.
        private readonly HashSet<(CoverageChangeKind, AssignmentRow)> _effective = [];

        public void AddTown(HistoricTown town, (TownArea From, DateTimeOffset At)[] townMoves, int[] assigned)
        {
            TownArea[] areas = [town.Area, .. townMoves.Select(move => move.From)];
            List<AssignmentRow> around =
            [
                .. rowsByPlace[new PlaceKey(CoverageLevel.Town, town.Id)],
                .. areas.Select(area => area.CountyId).Distinct()
                    .SelectMany(id => rowsByPlace[new PlaceKey(CoverageLevel.County, id)]),
                .. areas.Select(area => area.RegionId).Distinct()
                    .SelectMany(id => rowsByPlace[new PlaceKey(CoverageLevel.Region, id)])
            ];

            // The locations that never had an assignment of their own share one history.
            Collect(town, townMoves, around, town.Locations - assigned.Length);
            foreach (int location in assigned)
                Collect(town, townMoves, [.. around, .. rowsByPlace[new PlaceKey(CoverageLevel.Location, location)]], 1);
        }

        private void Collect(HistoricTown town, (TownArea From, DateTimeOffset At)[] townMoves,
            List<AssignmentRow> reaching, int count)
        {
            if (count == 0)
                return;
            foreach (OwnerChange change in LocationHistory.FindOwnerChanges(town.Area, townMoves, reaching))
            {
                if (change.Before?.RepId == change.After?.RepId)
                    continue;
                if (change.After?.RepId == repId)
                    Add(town, count, CoverageChangeKind.Gained, change, change.After, change.Before);
                else if (change.Before?.RepId == repId)
                    Add(town, count, CoverageChangeKind.Lost, change, change.Before, change.After);
            }
        }

        private void Add(HistoricTown town, int count, CoverageChangeKind kind, OwnerChange change,
            AssignmentRow mine, AssignmentRow? other)
        {
            if (change.At == (kind == CoverageChangeKind.Gained ? mine.AssignedAt : mine.EndedAt))
                _effective.Add((kind, mine));
            (Reason reason, string? place) = Explain(kind, change, other, town, reversals);
            _found[reason] = _found.TryGetValue(reason, out (int Count, string? Place) sofar)
                ? (sofar.Count + count, reason.Level == CoverageLevel.Location ? null : place)
                : (count, place);
        }

        public List<CoverageChange> Summarize(List<AssignmentRow> rows)
        {
            List<CoverageChange> changes =
            [
                .. _found.Select(change => new CoverageChange(
                    change.Key.At, change.Key.Kind, change.Value.Count, change.Key.Other, change.Key.Level,
                    change.Value.Place, change.Key.Batch, change.Key.IsReversal, change.Key.TownMove))
            ];
            AssignmentRow[] mine = [.. rows.Where(row => row.RepId == repId)];
            AddWithoutEffect(CoverageChangeKind.Assigned, mine
                .Where(row => !_effective.Contains((CoverageChangeKind.Gained, row)))
                .Select(row => (row, row.AssignedAt)));
            AddWithoutEffect(CoverageChangeKind.Ended, mine
                .Where(row => row.EndedAt is not null && !_effective.Contains((CoverageChangeKind.Lost, row)))
                .Select(row => (row, row.EndedAt!.Value)));

            return
            [
                .. changes
                    .OrderByDescending(change => change.At)
                    .ThenBy(change => change.Kind)
                    .ThenByDescending(change => change.Locations)
                    .ThenBy(change => change.Place, StringComparer.CurrentCultureIgnoreCase)
            ];

            // Locations that were assigned one by one at the same moment are one change, as they are above.
            void AddWithoutEffect(CoverageChangeKind kind, IEnumerable<(AssignmentRow Row, DateTimeOffset At)> assignments) =>
                changes.AddRange(assignments
                    .GroupBy(a => (a.At, a.Row.Level, PlaceId: a.Row.Level == CoverageLevel.Location ? 0 : a.Row.PlaceId))
                    .Select(together => new CoverageChange(
                        together.Key.At, kind, 0, null, together.Key.Level,
                        together.Count() == 1 ? together.First().Row.Place : null, null, false, null)));
        }
    }

    /// <summary>Finds out why a location changed owner, and the name of the place that this was about.</summary>
    private static (Reason Reason, string? Place) Explain(
        CoverageChangeKind kind,
        OwnerChange change,
        AssignmentRow? other,
        HistoricTown town,
        ILookup<DateTimeOffset, BatchLink> reversals)
    {
        var reason = new Reason(change.At, kind, other?.RepId, other?.RepName, null, null, null, false, null);
        if (change.TownMove is { } move)
            return (reason with { Level = CoverageLevel.Town, PlaceId = town.Id, TownMove = move }, town.Name);
        if (reversals[change.At].FirstOrDefault() is { } reversed)
            return (reason with { Batch = reversed, IsReversal = true }, null);

        // A new assignment explains the change. Without one it is the end of the previous one.
        AssignmentRow cause = change.After?.AssignedAt == change.At ? change.After : change.Before!;
        if (cause == change.After && cause.Batch is { } batch)
            return (reason with { Batch = batch }, null);
        return (
            reason with
            {
                Level = cause.Level, PlaceId = cause.Level == CoverageLevel.Location ? null : cause.PlaceId
            },
            cause.Place);
    }

    private static PlaceKey PlaceOf(AssignmentRow row) => new(row.Level, row.PlaceId);
}

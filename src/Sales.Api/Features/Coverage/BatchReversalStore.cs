using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Coverage;

/// <summary>What returning one location of a batch would mean. Only the first is proposed.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BatchReturnState>))]
internal enum BatchReturnState
{
    /// <summary>It still has its assignment from the batch, and would go back to the rep that the batch took it from.</summary>
    Unchanged,

    /// <summary>It has been reassigned since the batch.</summary>
    ChangedSince,

    /// <summary>It still has its assignment from the batch, but the area that it would follow again has another owner now.</summary>
    AreaChanged,

    /// <summary>It would keep the owner that it has, so there is nothing to return.</summary>
    SameOwner,

    /// <summary>It would go to someone who is no longer a rep, so it cannot be returned.</summary>
    NotARep
}

/// <summary>One location of a batch, and what returning it would do.</summary>
/// <param name="Owner">Who owns it now, or null when it is unassigned.</param>
/// <param name="ReturnsTo">Who would own it, or null when it would be unassigned.</param>
/// <param name="Key">
///     Stands for returning this location from exactly this owner to exactly that one. Null when it cannot be returned.
/// </param>
internal sealed record BatchReturn(
    BatchLocation Item, BatchReturnState State, EffectiveOwner? Owner, EffectiveOwner? ReturnsTo, string? Key)
{
    /// <summary>
    ///     The visit that would move to another rep with it. Null when there is none, when the rep who gets the location has
    ///     it already, or when the location can't be returned.
    /// </summary>
    public OpenVisit? Visit { get; init; }

    /// <summary>Whether that visit can stay with the rep who has it now, who has to be a rep still.</summary>
    public bool CanLeaveVisit { get; init; }
}

internal sealed record BatchReturns(BatchSummary Batch, IReadOnlyList<BatchReturn> Locations);

/// <summary>
///     Returns locations of a batch to how they were assigned before it. A location that had an assignment of its own gets
///     one like it. Any other loses its own assignment, and follows its town, county or region again.
/// </summary>
internal sealed class BatchReversalStore(OrderingDbContext db, BatchStore batches, TimeProvider timeProvider)
{
    private sealed record Place(int LocationId, string Name, int TownId, int CountyId, int RegionId);

    /// <summary>The current assignment of one place.</summary>
    private sealed record Holding(int Id, PlaceKey Place, string PlaceName, string RepId, string RepName, int? BatchId)
    {
        public EffectiveOwner Owner => new(RepId, RepName, Place.Level, PlaceName);
    }

    /// <summary>A location's own assignment that the batch replaced.</summary>
    private sealed record Replaced(int Id, string RepId, string RepName, int? BatchId);

    /// <param name="Own">The location's own assignment now, if any.</param>
    /// <param name="Restored">The assignment of its own that it had before the batch, if any.</param>
    private sealed record Return(BatchReturn Shown, Holding? Own, Replaced? Restored);

    /// <summary>Works out what reversing a batch would do, without changing anything. Null when it does not exist.</summary>
    /// <param name="repIds">The current reps, the only people a location can be returned to.</param>
    public async Task<BatchReturns?> PreviewAsync(
        int batchId, IReadOnlySet<string> repIds, CancellationToken cancellationToken = default)
    {
        if (await batches.FindAsync(batchId, cancellationToken) is not { } details)
            return null;

        List<Return> returns = await ReadAsync(details, repIds, cancellationToken);
        return new BatchReturns(details.Batch, await AddVisitsAsync(returns, repIds, cancellationToken));
    }

    /// <summary>Adds the open visits that would move with the locations that can be returned.</summary>
    private async Task<IReadOnlyList<BatchReturn>> AddVisitsAsync(
        List<Return> returns, IReadOnlySet<string> repIds, CancellationToken cancellationToken)
    {
        int[] offeredIds =
            [.. returns.Where(location => location.Shown.Key is not null).Select(location => location.Shown.Item.Location.Id)];
        IQueryable<Location> offered = db.Locations.Where(l => offeredIds.Contains(l.Id));
        DateOnly today = new BusinessCalendar(timeProvider).Today;
        Dictionary<int, OpenVisit> visits = (await db.ReadOpenVisitsAsync(offered, today, cancellationToken))
            .ToDictionary(visit => visit.LocationId);
        ILookup<int, string?> holders = await db.ReadVisitHoldersAsync(offered, today, cancellationToken);
        return [.. returns.Select(location => AddVisit(location.Shown))];

        BatchReturn AddVisit(BatchReturn location)
        {
            if (!visits.TryGetValue(location.Item.Location.Id, out OpenVisit? visit))
                return location;

            string?[] holderIds = [.. holders[visit.LocationId].Select(id => id ?? location.Owner?.RepId)];
            return Array.TrueForAll(holderIds, id => id == location.ReturnsTo?.RepId)
                ? location
                : location with
                {
                    Visit = visit, CanLeaveVisit = Array.TrueForAll(holderIds, id => id is not null && repIds.Contains(id))
                };
        }
    }

    /// <summary>
    ///     Returns the chosen locations with their open visits from this moment, and keeps every previous assignment in the
    ///     history. Answers how many went to whom, or null when any of the keys no longer holds, or visits would stay with
    ///     someone who is no longer a rep. Nothing changes then.
    /// </summary>
    /// <param name="keys">The <see cref="BatchReturn.Key" /> of each location, as the manager saw it.</param>
    /// <param name="leaveVisitsAt">
    ///     The locations whose open visits stay with the rep who has them now. Null when nobody was asked: then only visits
    ///     that were left with a rep before stay.
    /// </param>
    public Task<IReadOnlyList<OwnedLocations>?> ReverseAsync(
        int batchId,
        IReadOnlySet<string> repIds,
        IReadOnlyCollection<string> keys,
        string reversedById,
        IReadOnlySet<int>? leaveVisitsAt = null,
        CancellationToken cancellationToken = default)
    {
        HashSet<string> chosen = [.. keys];

        // Nobody can assign a rep between checking the keys and saving.
        return db.InSerializableTransactionAsync(async cancellation =>
        {
            if (await batches.FindAsync(batchId, cancellation) is not { } details)
                return null;

            List<Return> returns =
            [
                .. (await ReadAsync(details, repIds, cancellation))
                    .Where(location => location.Shown.Key is { } key && chosen.Contains(key))
            ];
            if (returns.Count == 0 || returns.Count != chosen.Count)
                return null;
            if (leaveVisitsAt is { Count: > 0 } &&
                (await AddVisitsAsync(returns, repIds, cancellation)).Any(location =>
                    location is { Visit: not null, CanLeaveVisit: false } &&
                    leaveVisitsAt.Contains(location.Item.Location.Id)))
                return null;

            DateTimeOffset now = timeProvider.GetUtcNow();
            int[] endedIds = [.. returns.Where(location => location.Own is not null).Select(location => location.Own!.Id)];
            foreach (TerritoryAssignment ended in await db.TerritoryAssignments
                         .Where(a => endedIds.Contains(a.Id)).ToListAsync(cancellation))
                ended.EndedAtUtc = now;

            // A restored assignment from an earlier batch is that batch's again, so that one can still be reversed.
            db.TerritoryAssignments.AddRange(returns.Where(location => location.Restored is not null).Select(location =>
                TerritoryAssignment.Start(new PlaceKey(CoverageLevel.Location, location.Shown.Item.Location.Id),
                    location.Restored!.RepId, reversedById, now, location.Restored.BatchId)));
            db.BatchReversals.Add(new BatchReversal
            {
                BatchId = batchId, ReversedAtUtc = now, ReversedById = reversedById, LocationCount = returns.Count
            });
            int[] returnedIds = [.. returns.Select(location => location.Shown.Item.Location.Id)];
            await db.SaveNewOwnersAsync(
                db.Locations.Where(l => returnedIds.Contains(l.Id)),
                new BusinessCalendar(timeProvider).Today,
                leaveVisitsAt is null ? null : new VisitChoice(false, [.. leaveVisitsAt]),
                cancellation);
            return (IReadOnlyList<OwnedLocations>?)OwnedLocations.Combine(returns.Select(location =>
                (location.Shown.ReturnsTo?.RepId, location.Shown.ReturnsTo?.RepName, 1)));
        }, cancellationToken);
    }

    private async Task<List<Return>> ReadAsync(
        BatchDetails details, IReadOnlySet<string> repIds, CancellationToken cancellationToken)
    {
        int batchId = details.Batch.Id;
        IQueryable<TerritoryAssignment> assignments = db.TerritoryAssignments.AsNoTracking();
        var batch = await db.AssignmentBatches.AsNoTracking()
            .Where(b => b.Id == batchId)
            .Select(b => new { b.FromRepId, b.CreatedAtUtc })
            .SingleAsync(cancellationToken);

        Dictionary<int, Place> places = await db.Locations.AsNoTracking()
            .Where(l => assignments.Any(a => a.BatchId == batchId && a.LocationId == l.Id))
            .Select(l => new Place(l.Id, l.Name, l.TownId, l.Town.CountyId, l.Town.County.RegionId))
            .ToDictionaryAsync(place => place.LocationId, cancellationToken);
        Dictionary<PlaceKey, Holding> holdings = await ReadHoldingsAsync(places.Values, cancellationToken);
        Dictionary<int, Replaced> replaced =
            await ReadReplacedAsync(batchId, batch.CreatedAtUtc, places.Keys, cancellationToken);

        var context = new ReversalContext(batchId, batch.FromRepId, repIds, places, holdings, replaced);
        return [.. details.Locations.Select(context.BuildReturn)];
    }

    // What the batch replaced ended at the very moment that the batch was made. Another change at that moment can
    // only have come later, and so has a later id.
    private async Task<Dictionary<int, Replaced>> ReadReplacedAsync(
        int batchId,
        DateTimeOffset createdAtUtc,
        IReadOnlyCollection<int> locationIds,
        CancellationToken cancellationToken)
    {
        IQueryable<TerritoryAssignment> assignments = db.TerritoryAssignments.AsNoTracking();
        int?[] ids = [.. locationIds.Select(id => (int?)id)];
        return (await assignments
                .Where(a => ids.Contains(a.LocationId) && a.EndedAtUtc == createdAtUtc &&
                    !assignments.Any(own => own.BatchId == batchId && own.LocationId == a.LocationId && own.Id <= a.Id))
                .Select(a => new { a.LocationId, Row = new Replaced(a.Id, a.RepId, a.Rep.Name, a.BatchId) })
                .ToListAsync(cancellationToken))
            .GroupBy(a => a.LocationId!.Value)
            .ToDictionary(group => group.Key, group => group.MaxBy(a => a.Row.Id)!.Row);
    }

    private sealed class ReversalContext(
        int batchId,
        string? fromRepId,
        IReadOnlySet<string> repIds,
        IReadOnlyDictionary<int, Place> places,
        IReadOnlyDictionary<PlaceKey, Holding> holdings,
        IReadOnlyDictionary<int, Replaced> replaced)
    {
        public Return BuildReturn(BatchLocation item)
        {
            Place place = places[item.Location.Id];
            Holding? own = holdings.GetValueOrDefault(new PlaceKey(CoverageLevel.Location, place.LocationId));
            Holding? area = FindAreaHolding(place);
            Replaced? restored = replaced.GetValueOrDefault(place.LocationId);

            EffectiveOwner? owner = (own ?? area)?.Owner;
            EffectiveOwner? returnsTo = restored is null
                ? area?.Owner
                : new EffectiveOwner(restored.RepId, restored.RepName, CoverageLevel.Location, place.Name);
            BatchReturnState state = ClassifyState(own, owner, returnsTo);
            string? returnKey = FormatKey(place.LocationId, state, own, area, restored);
            return new Return(new BatchReturn(item, state, owner, returnsTo, returnKey), own, restored);
        }

        private Holding? FindAreaHolding(Place place) =>
            holdings.GetValueOrDefault(new PlaceKey(CoverageLevel.Town, place.TownId)) ??
            holdings.GetValueOrDefault(new PlaceKey(CoverageLevel.County, place.CountyId)) ??
            holdings.GetValueOrDefault(new PlaceKey(CoverageLevel.Region, place.RegionId));

        private BatchReturnState ClassifyState(Holding? own, EffectiveOwner? owner, EffectiveOwner? returnsTo) =>
            owner?.RepId == returnsTo?.RepId ? BatchReturnState.SameOwner
            : returnsTo is not null && !repIds.Contains(returnsTo.RepId) ? BatchReturnState.NotARep
            : own?.BatchId != batchId ? BatchReturnState.ChangedSince
            : returnsTo?.RepId != fromRepId ? BatchReturnState.AreaChanged
            : BatchReturnState.Unchanged;

        // Assignments never change, so their ids say who has the location now and who would get it.
        private static string? FormatKey(
            int locationId, BatchReturnState state, Holding? own, Holding? area, Replaced? restored) =>
            state is BatchReturnState.SameOwner or BatchReturnState.NotARep
                ? null
                : FormattableString.Invariant(
                    $"{locationId}-{(own ?? area)?.Id ?? 0}-{restored?.Id ?? area?.Id ?? 0}");
    }

    /// <summary>Reads the current assignments of the locations themselves and of the areas around them.</summary>
    private async Task<Dictionary<PlaceKey, Holding>> ReadHoldingsAsync(
        IReadOnlyCollection<Place> places, CancellationToken cancellationToken)
    {
        int?[] locations = [.. places.Select(place => (int?)place.LocationId)];
        int?[] towns = [.. places.Select(place => (int?)place.TownId).Distinct()];
        int?[] counties = [.. places.Select(place => (int?)place.CountyId).Distinct()];
        int?[] regions = [.. places.Select(place => (int?)place.RegionId).Distinct()];
        var rows = await db.TerritoryAssignments.AsNoTracking()
            .Where(a => a.EndedAtUtc == null &&
                (locations.Contains(a.LocationId) || towns.Contains(a.TownId) ||
                 counties.Contains(a.CountyId) || regions.Contains(a.RegionId)))
            .Select(a => new
            {
                a.Id,
                a.RegionId,
                a.CountyId,
                a.TownId,
                a.LocationId,
                LocationName = (string?)a.Location!.Name,
                TownName = (string?)a.Town!.Name,
                CountyName = (string?)a.County!.Name,
                RegionName = (string?)a.Region!.Name,
                a.RepId,
                RepName = a.Rep.Name,
                a.BatchId
            })
            .ToListAsync(cancellationToken);
        return rows.Select(row => new Holding(
                row.Id,
                TerritoryAssignment.PlaceOf(row.RegionId, row.CountyId, row.TownId, row.LocationId),
                row.LocationName ?? row.TownName ?? row.CountyName ?? row.RegionName!,
                row.RepId,
                row.RepName,
                row.BatchId))
            .ToDictionary(holding => holding.Place);
    }
}

using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Targets;

internal sealed record LocationTargetListItem(
    int LocationId,
    string LocationName,
    string Town,
    string County,
    int CustomerId,
    string CustomerName,
    string? OwnerRepName,
    int? MasterLocationId,
    string? MasterLocationName,
    int OpenBranchCount,
    int TargetedBranchCount,
    decimal? OwnValueTarget,
    decimal? OwnUnitsTarget,
    decimal? ChainValueRollUp,
    decimal? ChainUnitsRollUp);

internal sealed record LocationTargetPage(
    TargetPeriodInfo Period,
    IReadOnlyList<ScopeArea> Area,
    bool Everywhere,
    string? Search,
    bool OnlyTargeted,
    int TargetedLocationCount,
    IReadOnlyList<LocationTargetListItem> Items,
    int? NextLocationId);

internal sealed record LocationTargetBranchRow(
    int LocationId,
    string Name,
    string Town,
    string County,
    string? OwnerRepName,
    decimal? ValueTarget,
    decimal? UnitsTarget,
    decimal? PriorValueTarget,
    decimal? PriorUnitsTarget);

internal sealed record ChainRollUpSummary(
    int OpenBranchCount,
    int ClosedBranchCount,
    int BranchesWithValue,
    int BranchesWithUnits,
    decimal BranchesValueTotal,
    decimal BranchesUnitsTotal,
    decimal ChainValueTotal,
    decimal ChainUnitsTotal,
    bool HasAnyTarget);

internal sealed record MasterLocationLink(int Id, string Name, string Town);

internal sealed record LocationTargetDetails(
    TargetPeriodInfo Period,
    int LocationId,
    string Name,
    string Town,
    string County,
    int CustomerId,
    string CustomerName,
    bool IsClosed,
    string? OwnerRepName,
    MasterLocationLink? MasterLocation,
    decimal? OwnValueTarget,
    decimal? OwnUnitsTarget,
    decimal? PriorOwnValueTarget,
    decimal? PriorOwnUnitsTarget,
    ChainRollUpSummary? Chain,
    IReadOnlyList<LocationTargetBranchRow> Branches,
    bool CanCarryForward,
    int PriorTargetCount,
    int ExistingTargetCount);

internal sealed record LocationTargetEntry(int LocationId, decimal? ValueTarget, decimal? UnitsTarget);

internal enum SaveLocationTargetsStatus
{
    Saved,
    NotFound,
    LocationClosed,
    InvalidMemberLocation
}

internal sealed record SavedLocationTargets(
    int LocationId, string LocationName, string PeriodCode, int SavedCount, int ClearedCount);

internal sealed record SaveLocationTargetsResult(
    SaveLocationTargetsStatus Status, SavedLocationTargets? Saved = null);

internal enum CarryForwardLocationStatus
{
    Copied,
    NotFound,
    LocationClosed,
    NoPriorTargets
}

internal sealed record CarryForwardLocationResult(
    CarryForwardLocationStatus Status,
    string? LocationName = null,
    string? FromPeriodCode = null,
    string? FromPeriodTitle = null,
    int CopiedCount = 0);

/// <summary>
///     Reads and sets Location Targets per Location and period with automatic Chain Roll-up on Master Locations
///     (<see cref="Location.MasterLocationId" />). Never aggregates across unrelated Locations of the same Customer,
///     and excludes <see cref="Customer.IsProspect" /> Locations throughout.
/// </summary>
internal sealed class LocationTargetStore(
    OrderingDbContext db,
    ManagedAreaStore areas,
    BusinessCalendar calendar,
    TimeProvider timeProvider)
{
    private const int PageLimit = CursorPagination.DefaultPageLimit;

    private sealed record StoredTarget(int LocationId, decimal? ValueTarget, decimal? UnitsTarget);

    private sealed record LocationPageRow(
        int Id,
        string Name,
        string Town,
        string County,
        int CustomerId,
        string CustomerName,
        int? MasterLocationId);

    private sealed record OpenBranchRow(int Id, string Name, string Town, string County);

    private sealed record ListLookups(
        Dictionary<int, string> OwnerNames,
        Dictionary<int, string> MasterNames,
        ILookup<int, int> BranchesByMaster,
        Dictionary<int, StoredTarget> Targets);

    public async Task<LocationTargetPage?> ListAsync(
        string managerId,
        TargetPeriod? requestedPeriod,
        string? search,
        bool everywhere,
        bool onlyTargeted,
        int? afterLocationId,
        CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today;
        TargetPeriod period = requestedPeriod ?? TargetPeriod.CurrentQuarter(today);
        IReadOnlyList<ScopeArea> area = await areas.ListAsync(managerId, cancellationToken);
        IQueryable<Location> known = db.Locations.AsNoTracking()
            .Where(l => !l.Customer.IsProspect)
            .NotClosedForGood();
        string? normalizedSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        IQueryable<Location> scoped = BuildScopedQuery(managerId, known, area.Count > 0 && !everywhere, normalizedSearch);

        int targetedCount = await scoped.CountAsync(
            l => db.LocationTargets.Any(t =>
                t.LocationId == l.Id &&
                t.PeriodKind == period.Kind &&
                t.Year == period.Year &&
                t.PeriodNumber == period.Number),
            cancellationToken);
        if (onlyTargeted)
            scoped = FilterToTargeted(scoped, known, period);

        IQueryable<Location>? after = await scoped.AfterAsync(known, afterLocationId, cancellationToken);
        if (after is null)
            return null;

        List<LocationPageRow> pageRows = await after
            .InListOrder()
            .Take(PageLimit + 1)
            .Select(l => new LocationPageRow(
                l.Id,
                l.Name,
                l.Town.Name,
                l.Town.County.Name,
                l.CustomerId,
                l.Customer.Name,
                l.MasterLocationId))
            .ToListAsync(cancellationToken);

        bool hasMore = CursorPagination.TrimLookahead(pageRows, PageLimit);
        ListLookups lookups = await ReadListLookupsAsync(known, pageRows, period, cancellationToken);
        List<LocationTargetListItem> items = [.. pageRows.Select(row => BuildListItem(row, lookups))];

        return new LocationTargetPage(
            TargetPeriodInfo.From(period, today),
            area,
            everywhere,
            normalizedSearch,
            onlyTargeted,
            targetedCount,
            items,
            hasMore && pageRows.Count > 0 ? pageRows[^1].Id : null);
    }

    public async Task<LocationTargetDetails?> ReadAsync(
        int locationId,
        TargetPeriod? requestedPeriod,
        CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today;
        TargetPeriod period = requestedPeriod ?? TargetPeriod.CurrentQuarter(today);
        TargetPeriod? prior = period.Previous();

        var location = await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId && !l.Customer.IsProspect)
            .Select(l => new
            {
                l.Id,
                l.Name,
                Town = l.Town.Name,
                County = l.Town.County.Name,
                l.CustomerId,
                CustomerName = l.Customer.Name,
                IsClosed = l.PermanentClosures.Any(c => c.ReopenedAtUtc == null),
                Master = l.MasterLocationId == null
                    ? null
                    : new MasterLocationLink(
                        l.MasterLocation!.Id, l.MasterLocation.Name, l.MasterLocation.Town.Name)
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (location is null)
            return null;

        int closedBranchCount = await db.Locations.AsNoTracking()
            .CountAsync(b => b.MasterLocationId == locationId && !b.Customer.IsProspect &&
                b.PermanentClosures.Any(c => c.ReopenedAtUtc == null), cancellationToken);
        List<OpenBranchRow> openBranches = await db.Locations.AsNoTracking()
            .Where(b => b.MasterLocationId == locationId && !b.Customer.IsProspect)
            .NotClosedForGood()
            .InListOrder()
            .Select(b => new OpenBranchRow(b.Id, b.Name, b.Town.Name, b.Town.County.Name))
            .ToListAsync(cancellationToken);

        int[] allIds = [locationId, .. openBranches.Select(b => b.Id)];
        Dictionary<int, string> ownerNames = await ReadOwnerNamesAsync(allIds, cancellationToken);
        (Dictionary<int, StoredTarget> currentMap, Dictionary<int, StoredTarget> priorMap) =
            await ReadDualPeriodTargetsAsync(allIds, period, prior, cancellationToken);

        currentMap.TryGetValue(locationId, out StoredTarget? ownCurrent);
        priorMap.TryGetValue(locationId, out StoredTarget? ownPrior);
        List<LocationTargetBranchRow> branchRows = BuildBranchRows(openBranches, ownerNames, currentMap, priorMap);
        ChainRollUpSummary? chain = RollUp(
            ownCurrent, [.. openBranches.Select(branch => branch.Id)], closedBranchCount, currentMap);

        return new LocationTargetDetails(
            TargetPeriodInfo.From(period, today),
            location.Id,
            location.Name,
            location.Town,
            location.County,
            location.CustomerId,
            location.CustomerName,
            location.IsClosed,
            ownerNames.GetValueOrDefault(locationId),
            location.Master,
            ownCurrent?.ValueTarget,
            ownCurrent?.UnitsTarget,
            ownPrior?.ValueTarget,
            ownPrior?.UnitsTarget,
            chain,
            branchRows,
            !location.IsClosed && prior is not null && priorMap.Count > 0,
            priorMap.Count,
            currentMap.Count);
    }

    private IQueryable<Location> BuildScopedQuery(
        string managerId, IQueryable<Location> known, bool isLimited, string? normalizedSearch)
    {
        IQueryable<Location> scoped = known;
        if (isLimited)
        {
            IQueryable<Location> inArea = areas.In(managerId, known);
            scoped = known.Where(l =>
                inArea.Any(a => a.Id == l.Id) ||
                known.Any(b => b.MasterLocationId == l.Id && inArea.Any(a => a.Id == b.Id)));
        }

        foreach (string word in SearchWords.Split(normalizedSearch))
            scoped = scoped.Where(l =>
                l.NormalizedName.Contains(word) ||
                l.Town.NormalizedName.Contains(word) ||
                l.Customer.NormalizedName.Contains(word));
        return scoped;
    }

    private IQueryable<Location> FilterToTargeted(
        IQueryable<Location> scoped, IQueryable<Location> known, TargetPeriod period) =>
        scoped.Where(l =>
            db.LocationTargets.Any(t =>
                t.LocationId == l.Id &&
                t.PeriodKind == period.Kind &&
                t.Year == period.Year &&
                t.PeriodNumber == period.Number) ||
            known.Any(b => b.MasterLocationId == l.Id &&
                db.LocationTargets.Any(t =>
                    t.LocationId == b.Id &&
                    t.PeriodKind == period.Kind &&
                    t.Year == period.Year &&
                    t.PeriodNumber == period.Number)));

    private async Task<ListLookups> ReadListLookupsAsync(
        IQueryable<Location> known,
        List<LocationPageRow> pageRows,
        TargetPeriod period,
        CancellationToken cancellationToken)
    {
        int[] pageIds = [.. pageRows.Select(r => r.Id)];
        int[] masterIds =
        [
            .. pageRows.Where(r => r.MasterLocationId != null).Select(r => r.MasterLocationId!.Value).Distinct()
        ];
        Dictionary<int, string> ownerNames = await ReadOwnerNamesAsync(pageIds, cancellationToken);
        Dictionary<int, string> masterNames = masterIds.Length == 0
            ? []
            : await db.Locations.AsNoTracking()
                .Where(l => masterIds.Contains(l.Id))
                .ToDictionaryAsync(l => l.Id, l => l.Name, cancellationToken);
        var openBranches = pageIds.Length == 0
            ? []
            : await known
                .Where(b => b.MasterLocationId != null && pageIds.Contains(b.MasterLocationId.Value))
                .Select(b => new { b.Id, MasterId = b.MasterLocationId!.Value })
                .ToListAsync(cancellationToken);
        int[] allTargetIds = [.. pageIds.Concat(openBranches.Select(b => b.Id)).Distinct()];
        Dictionary<int, StoredTarget> targetMap = allTargetIds.Length == 0
            ? []
            : await db.LocationTargets.AsNoTracking()
                .Where(t => allTargetIds.Contains(t.LocationId) &&
                    t.PeriodKind == period.Kind &&
                    t.Year == period.Year &&
                    t.PeriodNumber == period.Number)
                .Select(t => new StoredTarget(t.LocationId, t.ValueTarget, t.UnitsTarget))
                .ToDictionaryAsync(t => t.LocationId, cancellationToken);
        return new ListLookups(
            ownerNames, masterNames, openBranches.ToLookup(b => b.MasterId, b => b.Id), targetMap);
    }

    private Task<Dictionary<int, string>> ReadOwnerNamesAsync(int[] locationIds, CancellationToken cancellationToken) =>
        locationIds.Length == 0
            ? Task.FromResult<Dictionary<int, string>>([])
            : db.OwnersNow()
                .Where(o => locationIds.Contains(o.Location.Id) && o.RepId != null)
                .Join(db.Reps, o => o.RepId, r => r.Id, (o, r) => new { LocationId = o.Location.Id, r.Name })
                .ToDictionaryAsync(x => x.LocationId, x => x.Name, cancellationToken);

    private static LocationTargetListItem BuildListItem(LocationPageRow row, ListLookups lookups)
    {
        lookups.Targets.TryGetValue(row.Id, out StoredTarget? own);
        int[] branches = [.. lookups.BranchesByMaster[row.Id]];
        ChainRollUpSummary? chain = RollUp(own, branches, 0, lookups.Targets);
        int targetedBranches = branches.Count(lookups.Targets.ContainsKey);
        decimal? chainValue = chain is not null && (own?.ValueTarget != null || chain.BranchesWithValue > 0)
            ? chain.ChainValueTotal : null;
        decimal? chainUnits = chain is not null && (own?.UnitsTarget != null || chain.BranchesWithUnits > 0)
            ? chain.ChainUnitsTotal : null;

        return new LocationTargetListItem(
            row.Id,
            row.Name,
            row.Town,
            row.County,
            row.CustomerId,
            row.CustomerName,
            lookups.OwnerNames.GetValueOrDefault(row.Id),
            row.MasterLocationId,
            row.MasterLocationId is { } mid ? lookups.MasterNames.GetValueOrDefault(mid) : null,
            branches.Length,
            targetedBranches,
            own?.ValueTarget,
            own?.UnitsTarget,
            chainValue,
            chainUnits);
    }

    private async Task<(Dictionary<int, StoredTarget> Current, Dictionary<int, StoredTarget> Prior)>
        ReadDualPeriodTargetsAsync(
            int[] locationIds, TargetPeriod period, TargetPeriod? prior, CancellationToken cancellationToken)
    {
        var storedRows = await db.LocationTargets.AsNoTracking()
            .Where(t => locationIds.Contains(t.LocationId) && t.PeriodKind == period.Kind &&
                ((t.Year == period.Year && t.PeriodNumber == period.Number) ||
                 (prior != null && t.Year == prior.Value.Year && t.PeriodNumber == prior.Value.Number)))
            .Select(t => new { t.LocationId, t.Year, t.PeriodNumber, t.ValueTarget, t.UnitsTarget })
            .ToListAsync(cancellationToken);

        Dictionary<int, StoredTarget> currentMap = [];
        Dictionary<int, StoredTarget> priorMap = [];
        foreach (var row in storedRows)
        {
            var entry = new StoredTarget(row.LocationId, row.ValueTarget, row.UnitsTarget);
            if (row.Year == period.Year && row.PeriodNumber == period.Number)
                currentMap[row.LocationId] = entry;
            else
                priorMap[row.LocationId] = entry;
        }

        return (currentMap, priorMap);
    }

    private static List<LocationTargetBranchRow> BuildBranchRows(
        List<OpenBranchRow> openBranches,
        Dictionary<int, string> ownerNames,
        Dictionary<int, StoredTarget> currentMap,
        Dictionary<int, StoredTarget> priorMap) =>
    [
        .. openBranches.Select(b =>
        {
            currentMap.TryGetValue(b.Id, out StoredTarget? current);
            priorMap.TryGetValue(b.Id, out StoredTarget? previous);
            return new LocationTargetBranchRow(
                b.Id,
                b.Name,
                b.Town,
                b.County,
                ownerNames.GetValueOrDefault(b.Id),
                current?.ValueTarget,
                current?.UnitsTarget,
                previous?.ValueTarget,
                previous?.UnitsTarget);
        })
    ];

    private static ChainRollUpSummary? RollUp(StoredTarget? own, int[] open, int closed,
        IReadOnlyDictionary<int, StoredTarget> targets)
    {
        if (open.Length == 0 && closed == 0)
            return null;

        int withValue = 0, withUnits = 0;
        decimal value = 0m, units = 0m;
        foreach (int id in open)
        {
            if (!targets.TryGetValue(id, out StoredTarget? branch))
                continue;
            if (branch.ValueTarget is { } amount)
            {
                value += amount;
                withValue++;
            }
            if (branch.UnitsTarget is { } quantity)
            {
                units += quantity;
                withUnits++;
            }
        }

        return new ChainRollUpSummary(open.Length, closed, withValue, withUnits, value, units,
            value + (own?.ValueTarget ?? 0m), units + (own?.UnitsTarget ?? 0m),
            withValue > 0 || withUnits > 0 || own is not null);
    }

    public async Task<SaveLocationTargetsResult> SaveAsync(
        string managerId,
        int rootLocationId,
        TargetPeriod period,
        IReadOnlyList<LocationTargetEntry> entries,
        CancellationToken cancellationToken = default)
    {
        var root = await db.Locations.AsNoTracking()
            .Where(l => l.Id == rootLocationId && !l.Customer.IsProspect)
            .Select(l => new
            {
                l.Id,
                l.Name,
                IsClosed = l.PermanentClosures.Any(c => c.ReopenedAtUtc == null)
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (root is null)
            return new SaveLocationTargetsResult(SaveLocationTargetsStatus.NotFound);
        if (root.IsClosed)
            return new SaveLocationTargetsResult(SaveLocationTargetsStatus.LocationClosed);

        HashSet<int> allowedIds =
        [
            rootLocationId,
            .. await db.Locations.AsNoTracking()
                .Where(b => b.MasterLocationId == rootLocationId && !b.Customer.IsProspect)
                .NotClosedForGood()
                .Select(b => b.Id)
                .ToListAsync(cancellationToken)
        ];

        if (entries.Any(e => !allowedIds.Contains(e.LocationId)))
            return new SaveLocationTargetsResult(SaveLocationTargetsStatus.InvalidMemberLocation);

        int[] entryIds = [.. entries.Select(e => e.LocationId)];
        DateTimeOffset now = timeProvider.GetUtcNow();

        SavedLocationTargets saved = await db.InSerializableTransactionAsync(async cancellation =>
        {
            Dictionary<int, LocationTarget> existing = entryIds.Length == 0
                ? []
                : await db.LocationTargets
                    .Where(t => entryIds.Contains(t.LocationId) &&
                        t.PeriodKind == period.Kind &&
                        t.Year == period.Year &&
                        t.PeriodNumber == period.Number)
                    .ToDictionaryAsync(t => t.LocationId, cancellation);

            var changes = entries.Select(entry => (entry.LocationId, entry.ValueTarget, entry.UnitsTarget));
            (int savedCount, int clearedCount) = Apply(existing, changes, period, now, managerId);
            await db.SaveChangesAsync(cancellation);
            return new SavedLocationTargets(root.Id, root.Name, period.Code, savedCount, clearedCount);
        }, cancellationToken);

        return new SaveLocationTargetsResult(SaveLocationTargetsStatus.Saved, saved);
    }

    public async Task<CarryForwardLocationResult> CarryForwardAsync(
        string managerId,
        int rootLocationId,
        TargetPeriod period,
        CancellationToken cancellationToken = default)
    {
        var root = await db.Locations.AsNoTracking()
            .Where(l => l.Id == rootLocationId && !l.Customer.IsProspect)
            .Select(l => new
            {
                l.Id,
                l.Name,
                IsClosed = l.PermanentClosures.Any(c => c.ReopenedAtUtc == null)
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (root is null)
            return new CarryForwardLocationResult(CarryForwardLocationStatus.NotFound);
        if (root.IsClosed)
            return new CarryForwardLocationResult(CarryForwardLocationStatus.LocationClosed, root.Name);

        if (period.Previous() is not { } prior)
            return new CarryForwardLocationResult(CarryForwardLocationStatus.NoPriorTargets, root.Name);

        int[] scopeIds =
        [
            rootLocationId,
            .. await db.Locations.AsNoTracking()
                .Where(b => b.MasterLocationId == rootLocationId && !b.Customer.IsProspect)
                .NotClosedForGood()
                .Select(b => b.Id)
                .ToListAsync(cancellationToken)
        ];

        DateTimeOffset now = timeProvider.GetUtcNow();
        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            Dictionary<int, StoredTarget> priorMap = await db.LocationTargets.AsNoTracking()
                .Where(t => scopeIds.Contains(t.LocationId) &&
                    t.PeriodKind == prior.Kind &&
                    t.Year == prior.Year &&
                    t.PeriodNumber == prior.Number)
                .ToDictionaryAsync(
                    t => t.LocationId,
                    t => new StoredTarget(t.LocationId, t.ValueTarget, t.UnitsTarget),
                    cancellation);

            if (priorMap.Count == 0)
                return new CarryForwardLocationResult(CarryForwardLocationStatus.NoPriorTargets, root.Name);

            Dictionary<int, LocationTarget> existing = await db.LocationTargets
                .Where(t => scopeIds.Contains(t.LocationId) &&
                    t.PeriodKind == period.Kind &&
                    t.Year == period.Year &&
                    t.PeriodNumber == period.Number)
                .ToDictionaryAsync(t => t.LocationId, cancellation);

            var changes = scopeIds.Select(id =>
            {
                StoredTarget? source = priorMap.GetValueOrDefault(id);
                return (id, source?.ValueTarget, source?.UnitsTarget);
            });
            Apply(existing, changes, period, now, managerId);
            await db.SaveChangesAsync(cancellation);
            return new CarryForwardLocationResult(
                CarryForwardLocationStatus.Copied, root.Name, prior.Code, prior.Title, priorMap.Count);
        }, cancellationToken);
    }

    private (int Saved, int Cleared) Apply(
        IReadOnlyDictionary<int, LocationTarget> existing,
        IEnumerable<(int Key, decimal? Value, decimal? Units)> changes,
        TargetPeriod period,
        DateTimeOffset now,
        string managerId) =>
        TargetWriter.Apply(db.LocationTargets, existing, changes, id => new LocationTarget
        {
            LocationId = id,
            PeriodKind = period.Kind,
            Year = period.Year,
            PeriodNumber = period.Number,
            UpdatedAtUtc = now,
            UpdatedById = managerId
        }, now, managerId);
}

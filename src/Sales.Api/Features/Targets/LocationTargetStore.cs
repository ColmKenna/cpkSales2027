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
        bool isLimited = area.Count > 0 && !everywhere;

        IQueryable<Location> known = db.Locations.AsNoTracking()
            .Where(l => !l.Customer.IsProspect)
            .NotClosedForGood();
        IQueryable<Location> scoped = known;
        if (isLimited)
        {
            IQueryable<Location> inArea = areas.In(managerId, known);
            scoped = known.Where(l =>
                inArea.Any(a => a.Id == l.Id) ||
                known.Any(b => b.MasterLocationId == l.Id && inArea.Any(a => a.Id == b.Id)));
        }

        string? normalizedSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        foreach (string word in NameRules.SplitWords(normalizedSearch))
            scoped = scoped.Where(l =>
                l.NormalizedName.Contains(word) ||
                l.Town.NormalizedName.Contains(word) ||
                l.Customer.NormalizedName.Contains(word));

        int targetedCount = await scoped.CountAsync(
            l => db.LocationTargets.Any(t =>
                t.LocationId == l.Id &&
                t.PeriodKind == period.Kind &&
                t.Year == period.Year &&
                t.PeriodNumber == period.Number),
            cancellationToken);

        if (onlyTargeted)
        {
            scoped = scoped.Where(l =>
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
        }

        IQueryable<Location>? after = await scoped.AfterAsync(known, afterLocationId, cancellationToken);
        if (after is null)
            return null;

        var pageRows = await after
            .InListOrder()
            .Take(PageLimit + 1)
            .Select(l => new
            {
                l.Id,
                l.Name,
                Town = l.Town.Name,
                County = l.Town.County.Name,
                l.CustomerId,
                CustomerName = l.Customer.Name,
                l.MasterLocationId
            })
            .ToListAsync(cancellationToken);

        bool hasMore = pageRows.Count > PageLimit;
        if (hasMore)
            pageRows.RemoveAt(PageLimit);

        int[] pageIds = [.. pageRows.Select(r => r.Id)];
        int[] masterIds = [.. pageRows.Where(r => r.MasterLocationId != null).Select(r => r.MasterLocationId!.Value).Distinct()];

        Dictionary<int, string> ownerNames = pageIds.Length == 0
            ? []
            : await db.OwnersNow()
                .Where(o => pageIds.Contains(o.Location.Id) && o.RepId != null)
                .Join(db.Reps, o => o.RepId, r => r.Id, (o, r) => new { LocationId = o.Location.Id, r.Name })
                .ToDictionaryAsync(x => x.LocationId, x => x.Name, cancellationToken);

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

        ILookup<int, int> branchesByMaster = openBranches.ToLookup(b => b.MasterId, b => b.Id);

        List<LocationTargetListItem> items =
        [
            .. pageRows.Select(row =>
            {
                targetMap.TryGetValue(row.Id, out StoredTarget? own);
                int[] branches = [.. branchesByMaster[row.Id]];
                int targetedBranches = 0;
                decimal? chainValue = null;
                decimal? chainUnits = null;

                if (branches.Length > 0)
                {
                    decimal valueSum = own?.ValueTarget ?? 0m;
                    bool hasValue = own?.ValueTarget is not null;
                    decimal unitsSum = own?.UnitsTarget ?? 0m;
                    bool hasUnits = own?.UnitsTarget is not null;

                    foreach (int branchId in branches)
                    {
                        if (!targetMap.TryGetValue(branchId, out StoredTarget? branchTarget))
                            continue;
                        targetedBranches++;
                        if (branchTarget.ValueTarget is { } bv)
                        {
                            valueSum += bv;
                            hasValue = true;
                        }
                        if (branchTarget.UnitsTarget is { } bu)
                        {
                            unitsSum += bu;
                            hasUnits = true;
                        }
                    }

                    if (hasValue) chainValue = valueSum;
                    if (hasUnits) chainUnits = unitsSum;
                }

                return new LocationTargetListItem(
                    row.Id,
                    row.Name,
                    row.Town,
                    row.County,
                    row.CustomerId,
                    row.CustomerName,
                    ownerNames.GetValueOrDefault(row.Id),
                    row.MasterLocationId,
                    row.MasterLocationId is { } mid ? masterNames.GetValueOrDefault(mid) : null,
                    branches.Length,
                    targetedBranches,
                    own?.ValueTarget,
                    own?.UnitsTarget,
                    chainValue,
                    chainUnits);
            })
        ];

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

        var openBranches = await db.Locations.AsNoTracking()
            .Where(b => b.MasterLocationId == locationId && !b.Customer.IsProspect)
            .NotClosedForGood()
            .InListOrder()
            .Select(b => new
            {
                b.Id,
                b.Name,
                Town = b.Town.Name,
                County = b.Town.County.Name
            })
            .ToListAsync(cancellationToken);

        int[] allIds = [locationId, .. openBranches.Select(b => b.Id)];

        Dictionary<int, string> ownerNames = await db.OwnersNow()
            .Where(o => allIds.Contains(o.Location.Id) && o.RepId != null)
            .Join(db.Reps, o => o.RepId, r => r.Id, (o, r) => new { LocationId = o.Location.Id, r.Name })
            .ToDictionaryAsync(x => x.LocationId, x => x.Name, cancellationToken);

        var storedRows = await db.LocationTargets.AsNoTracking()
            .Where(t => allIds.Contains(t.LocationId) && t.PeriodKind == period.Kind &&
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

        currentMap.TryGetValue(locationId, out StoredTarget? ownCurrent);
        priorMap.TryGetValue(locationId, out StoredTarget? ownPrior);

        List<LocationTargetBranchRow> branchRows =
        [
            .. openBranches.Select(b =>
            {
                currentMap.TryGetValue(b.Id, out StoredTarget? bc);
                priorMap.TryGetValue(b.Id, out StoredTarget? bp);
                return new LocationTargetBranchRow(
                    b.Id,
                    b.Name,
                    b.Town,
                    b.County,
                    ownerNames.GetValueOrDefault(b.Id),
                    bc?.ValueTarget,
                    bc?.UnitsTarget,
                    bp?.ValueTarget,
                    bp?.UnitsTarget);
            })
        ];

        ChainRollUpSummary? chain = null;
        if (openBranches.Count > 0 || closedBranchCount > 0)
        {
            int branchesWithValue = 0;
            int branchesWithUnits = 0;
            decimal branchesValueTotal = 0m;
            decimal branchesUnitsTotal = 0m;
            foreach (LocationTargetBranchRow b in branchRows)
            {
                if (b.ValueTarget is { } bv)
                {
                    branchesValueTotal += bv;
                    branchesWithValue++;
                }
                if (b.UnitsTarget is { } bu)
                {
                    branchesUnitsTotal += bu;
                    branchesWithUnits++;
                }
            }

            decimal chainValueTotal = branchesValueTotal + (ownCurrent?.ValueTarget ?? 0m);
            decimal chainUnitsTotal = branchesUnitsTotal + (ownCurrent?.UnitsTarget ?? 0m);
            bool hasAny = branchesWithValue > 0 || branchesWithUnits > 0 || ownCurrent is not null;

            chain = new ChainRollUpSummary(
                openBranches.Count,
                closedBranchCount,
                branchesWithValue,
                branchesWithUnits,
                branchesValueTotal,
                branchesUnitsTotal,
                chainValueTotal,
                chainUnitsTotal,
                hasAny);
        }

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

            int savedCount = 0;
            int clearedCount = 0;
            foreach (LocationTargetEntry entry in entries)
            {
                bool isBlank = entry.ValueTarget is null && entry.UnitsTarget is null;
                if (isBlank)
                {
                    if (existing.TryGetValue(entry.LocationId, out LocationTarget? toRemove))
                    {
                        db.LocationTargets.Remove(toRemove);
                        clearedCount++;
                    }
                    continue;
                }

                if (existing.TryGetValue(entry.LocationId, out LocationTarget? current))
                {
                    current.ValueTarget = entry.ValueTarget;
                    current.UnitsTarget = entry.UnitsTarget;
                    current.UpdatedAtUtc = now;
                    current.UpdatedById = managerId;
                }
                else
                {
                    db.LocationTargets.Add(new LocationTarget
                    {
                        LocationId = entry.LocationId,
                        PeriodKind = period.Kind,
                        Year = period.Year,
                        PeriodNumber = period.Number,
                        ValueTarget = entry.ValueTarget,
                        UnitsTarget = entry.UnitsTarget,
                        UpdatedAtUtc = now,
                        UpdatedById = managerId
                    });
                }

                savedCount++;
            }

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

            foreach (int locId in scopeIds)
            {
                if (!priorMap.TryGetValue(locId, out StoredTarget? source))
                {
                    if (existing.TryGetValue(locId, out LocationTarget? toRemove))
                        db.LocationTargets.Remove(toRemove);
                    continue;
                }

                if (existing.TryGetValue(locId, out LocationTarget? current))
                {
                    current.ValueTarget = source.ValueTarget;
                    current.UnitsTarget = source.UnitsTarget;
                    current.UpdatedAtUtc = now;
                    current.UpdatedById = managerId;
                }
                else
                {
                    db.LocationTargets.Add(new LocationTarget
                    {
                        LocationId = locId,
                        PeriodKind = period.Kind,
                        Year = period.Year,
                        PeriodNumber = period.Number,
                        ValueTarget = source.ValueTarget,
                        UnitsTarget = source.UnitsTarget,
                        UpdatedAtUtc = now,
                        UpdatedById = managerId
                    });
                }
            }

            await db.SaveChangesAsync(cancellation);
            return new CarryForwardLocationResult(
                CarryForwardLocationStatus.Copied, root.Name, prior.Code, prior.Title, priorMap.Count);
        }, cancellationToken);
    }
}

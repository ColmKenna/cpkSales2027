using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Targets;

internal sealed record TargetPeriodInfo(
    string Code,
    TargetPeriodKind Kind,
    int Year,
    int Number,
    string Title,
    DateOnly StartsOn,
    DateOnly EndsOn,
    string? PreviousCode,
    string? PreviousTitle,
    string? NextCode,
    string? NextTitle,
    string AlternateModeCode)
{
    public static TargetPeriodInfo From(TargetPeriod period, DateOnly today)
    {
        TargetPeriod? previous = period.Previous();
        TargetPeriod? next = period.Next();
        TargetPeriod alternate = period.Kind == TargetPeriodKind.Quarter
            ? period.ToMonth(today)
            : period.ToQuarter();
        return new TargetPeriodInfo(
            period.Code,
            period.Kind,
            period.Year,
            period.Number,
            period.Title,
            period.StartsOn,
            period.EndsOn,
            previous?.Code,
            previous?.Title,
            next?.Code,
            next?.Title,
            alternate.Code);
    }
}

internal sealed record RepTargetRow(
    string RepId,
    string Name,
    string? Email,
    decimal? ValueTarget,
    decimal? UnitsTarget,
    decimal? PriorValueTarget,
    decimal? PriorUnitsTarget);

internal sealed record RepTargetSheet(
    TargetPeriodInfo Period,
    IReadOnlyList<ScopeArea> Area,
    bool Everywhere,
    IReadOnlyList<RepTargetRow> Reps,
    bool CanCarryForward,
    int PriorTargetCount,
    int ExistingTargetCount);

internal sealed record RepTargetEntry(string RepId, decimal? ValueTarget, decimal? UnitsTarget);

internal sealed record SavedRepTargets(string PeriodCode, int SavedCount, int ClearedCount);

internal enum CarryForwardStatus
{
    Copied,
    NoPriorTargets,
    UnknownRep
}

internal sealed record CarryForwardResult(
    CarryForwardStatus Status,
    string? FromPeriodCode = null,
    string? FromPeriodTitle = null,
    int CopiedCount = 0);

/// <summary>
///     Reads and sets value and/or unit targets per rep and calendar period.
///     Blank means no target is set (no row stored), never zero. No team target is ever stored.
/// </summary>
internal sealed class RepTargetStore(
    OrderingDbContext db,
    ManagedAreaStore areas,
    RepStore repStore,
    BusinessCalendar calendar,
    TimeProvider timeProvider)
{
    private sealed record StoredTarget(string RepId, decimal? ValueTarget, decimal? UnitsTarget);

    public async Task<RepTargetSheet> ReadSheetAsync(
        string managerId,
        IReadOnlyList<StaffMember> currentReps,
        TargetPeriod? requestedPeriod,
        bool everywhere,
        CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today;
        TargetPeriod period = requestedPeriod ?? TargetPeriod.CurrentQuarter(today);
        TargetPeriod? prior = period.Previous();
        IReadOnlyList<ScopeArea> area = await areas.ListAsync(managerId, cancellationToken);
        bool isLimited = area.Count > 0 && !everywhere;
        List<StaffMember> reps = await FilterRepsAsync(managerId, currentReps, isLimited, cancellationToken);
        string[] repIds = [.. reps.Select(rep => rep.Id)];

        Dictionary<string, StoredTarget> currentMap = [];
        Dictionary<string, StoredTarget> priorMap = [];
        if (repIds.Length > 0)
        {
            var rows = await db.RepTargets.AsNoTracking()
                .Where(t => repIds.Contains(t.RepId) && t.PeriodKind == period.Kind &&
                    ((t.Year == period.Year && t.PeriodNumber == period.Number) ||
                     (prior != null && t.Year == prior.Value.Year && t.PeriodNumber == prior.Value.Number)))
                .Select(t => new { t.RepId, t.Year, t.PeriodNumber, t.ValueTarget, t.UnitsTarget })
                .ToListAsync(cancellationToken);

            foreach (var row in rows)
            {
                var target = new StoredTarget(row.RepId, row.ValueTarget, row.UnitsTarget);
                if (row.Year == period.Year && row.PeriodNumber == period.Number)
                    currentMap[row.RepId] = target;
                else
                    priorMap[row.RepId] = target;
            }
        }

        List<RepTargetRow> targetRows =
        [
            .. reps.Select(rep =>
            {
                currentMap.TryGetValue(rep.Id, out StoredTarget? current);
                priorMap.TryGetValue(rep.Id, out StoredTarget? previous);
                return new RepTargetRow(
                    rep.Id,
                    rep.Name,
                    rep.Email,
                    current?.ValueTarget,
                    current?.UnitsTarget,
                    previous?.ValueTarget,
                    previous?.UnitsTarget);
            })
        ];

        return new RepTargetSheet(
            TargetPeriodInfo.From(period, today),
            area,
            everywhere,
            targetRows,
            prior is not null && priorMap.Count > 0,
            priorMap.Count,
            currentMap.Count);
    }

    /// <summary>
    ///     Saves targets for the submitted reps in one serializable transaction. A blank row removes any existing row.
    ///     Returns null if any submitted rep id is not a current rep.
    /// </summary>
    public async Task<SavedRepTargets?> SaveAsync(
        string managerId,
        IReadOnlyList<StaffMember> currentReps,
        TargetPeriod period,
        IReadOnlyList<RepTargetEntry> entries,
        CancellationToken cancellationToken = default)
    {
        Dictionary<string, StaffMember> membersById = currentReps.ToDictionary(r => r.Id, StringComparer.Ordinal);
        foreach (RepTargetEntry entry in entries)
        {
            if (!membersById.ContainsKey(entry.RepId))
                return null;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        string[] repIds = [.. entries.Select(e => e.RepId)];

        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            foreach (RepTargetEntry entry in entries.Where(e => e.ValueTarget is not null || e.UnitsTarget is not null))
                await repStore.SaveAsync(membersById[entry.RepId], cancellation);

            Dictionary<string, RepTarget> existing = repIds.Length == 0
                ? []
                : await db.RepTargets
                    .Where(t => repIds.Contains(t.RepId) &&
                        t.PeriodKind == period.Kind &&
                        t.Year == period.Year &&
                        t.PeriodNumber == period.Number)
                    .ToDictionaryAsync(t => t.RepId, StringComparer.Ordinal, cancellation);

            int savedCount = 0;
            int clearedCount = 0;
            foreach (RepTargetEntry entry in entries)
            {
                bool isBlank = entry.ValueTarget is null && entry.UnitsTarget is null;
                if (isBlank)
                {
                    if (existing.TryGetValue(entry.RepId, out RepTarget? toRemove))
                    {
                        db.RepTargets.Remove(toRemove);
                        clearedCount++;
                    }
                    continue;
                }

                if (existing.TryGetValue(entry.RepId, out RepTarget? current))
                {
                    current.ValueTarget = entry.ValueTarget;
                    current.UnitsTarget = entry.UnitsTarget;
                    current.UpdatedAtUtc = now;
                    current.UpdatedById = managerId;
                }
                else
                {
                    db.RepTargets.Add(new RepTarget
                    {
                        RepId = entry.RepId,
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
            return new SavedRepTargets(period.Code, savedCount, clearedCount);
        }, cancellationToken);
    }

    /// <summary>
    ///     Copies the previous period's targets onto the requested period for the scoped (or explicitly listed) reps.
    ///     Reps without a prior target have any target in the destination period removed so blanks remain blank.
    /// </summary>
    public async Task<CarryForwardResult> CarryForwardAsync(
        string managerId,
        IReadOnlyList<StaffMember> currentReps,
        TargetPeriod period,
        IReadOnlyList<string>? repIds,
        bool everywhere,
        CancellationToken cancellationToken = default)
    {
        if (period.Previous() is not { } prior)
            return new CarryForwardResult(CarryForwardStatus.NoPriorTargets);

        List<StaffMember> targets;
        if (repIds is { Count: > 0 })
        {
            Dictionary<string, StaffMember> membersById = currentReps.ToDictionary(r => r.Id, StringComparer.Ordinal);
            targets = [];
            foreach (string id in repIds.Distinct(StringComparer.Ordinal))
            {
                if (!membersById.TryGetValue(id, out StaffMember? member))
                    return new CarryForwardResult(CarryForwardStatus.UnknownRep);
                targets.Add(member);
            }
        }
        else
        {
            IReadOnlyList<ScopeArea> area = await areas.ListAsync(managerId, cancellationToken);
            bool isLimited = area.Count > 0 && !everywhere;
            targets = await FilterRepsAsync(managerId, currentReps, isLimited, cancellationToken);
        }

        if (targets.Count == 0)
            return new CarryForwardResult(CarryForwardStatus.NoPriorTargets);

        string[] targetIds = [.. targets.Select(t => t.Id)];
        DateTimeOffset now = timeProvider.GetUtcNow();

        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            Dictionary<string, StoredTarget> priorMap = await db.RepTargets.AsNoTracking()
                .Where(t => targetIds.Contains(t.RepId) &&
                    t.PeriodKind == prior.Kind &&
                    t.Year == prior.Year &&
                    t.PeriodNumber == prior.Number)
                .ToDictionaryAsync(
                    t => t.RepId,
                    t => new StoredTarget(t.RepId, t.ValueTarget, t.UnitsTarget),
                    StringComparer.Ordinal,
                    cancellation);

            if (priorMap.Count == 0)
                return new CarryForwardResult(CarryForwardStatus.NoPriorTargets);

            foreach (StaffMember member in targets.Where(m => priorMap.ContainsKey(m.Id)))
                await repStore.SaveAsync(member, cancellation);

            Dictionary<string, RepTarget> existing = await db.RepTargets
                .Where(t => targetIds.Contains(t.RepId) &&
                    t.PeriodKind == period.Kind &&
                    t.Year == period.Year &&
                    t.PeriodNumber == period.Number)
                .ToDictionaryAsync(t => t.RepId, StringComparer.Ordinal, cancellation);

            foreach (StaffMember member in targets)
            {
                if (!priorMap.TryGetValue(member.Id, out StoredTarget? source))
                {
                    if (existing.TryGetValue(member.Id, out RepTarget? toRemove))
                        db.RepTargets.Remove(toRemove);
                    continue;
                }

                if (existing.TryGetValue(member.Id, out RepTarget? current))
                {
                    current.ValueTarget = source.ValueTarget;
                    current.UnitsTarget = source.UnitsTarget;
                    current.UpdatedAtUtc = now;
                    current.UpdatedById = managerId;
                }
                else
                {
                    db.RepTargets.Add(new RepTarget
                    {
                        RepId = member.Id,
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
            return new CarryForwardResult(CarryForwardStatus.Copied, prior.Code, prior.Title, priorMap.Count);
        }, cancellationToken);
    }

    private async Task<List<StaffMember>> FilterRepsAsync(
        string managerId,
        IReadOnlyList<StaffMember> currentReps,
        bool isLimited,
        CancellationToken cancellationToken)
    {
        IEnumerable<StaffMember> filtered = currentReps;
        if (isLimited)
        {
            IQueryable<Location> own = areas.In(
                managerId,
                db.Locations.AsNoTracking().Where(l => !l.Customer.IsProspect).NotClosedForGood());
            HashSet<string> ownRepIds =
            [
                .. (await db.OwnersNow()
                    .Where(owner => owner.RepId != null && own.Any(l => l.Id == owner.Location.Id))
                    .Select(owner => owner.RepId!)
                    .Distinct()
                    .ToListAsync(cancellationToken))
            ];
            filtered = filtered.Where(rep => ownRepIds.Contains(rep.Id));
        }

        return
        [
            .. filtered
                .OrderBy(rep => rep.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(rep => rep.Id, StringComparer.Ordinal)
        ];
    }
}

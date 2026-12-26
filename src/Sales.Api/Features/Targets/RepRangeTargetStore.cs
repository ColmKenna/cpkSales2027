using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Targets;

internal sealed record TargetRangeOption(
    int Id, string Name, int ProductCount, bool IsArchived, int TargetedRepCount);

internal sealed record RepRangeTargetSheet(
    TargetPeriodInfo Period,
    IReadOnlyList<ScopeArea> Area,
    bool Everywhere,
    IReadOnlyList<TargetRangeOption> Ranges,
    TargetRangeOption? SelectedRange,
    IReadOnlyList<RepTargetRow> Reps,
    bool CanCarryForward,
    int PriorTargetCount,
    int ExistingTargetCount);

internal enum SaveRepRangeStatus
{
    Saved,
    UnknownRange,
    ArchivedRange,
    UnknownRep
}

internal sealed record SavedRepRangeTargets(
    int RangeId, string RangeName, string PeriodCode, int SavedCount, int ClearedCount);

internal sealed record SaveRepRangeResult(SaveRepRangeStatus Status, SavedRepRangeTargets? Saved = null);

internal enum CarryForwardRangeStatus
{
    Copied,
    UnknownRange,
    ArchivedRange,
    NoPriorTargets,
    UnknownRep
}

internal sealed record CarryForwardRangeResult(
    CarryForwardRangeStatus Status,
    string? RangeName = null,
    string? FromPeriodCode = null,
    string? FromPeriodTitle = null,
    int CopiedCount = 0);

/// <summary>
///     Reads and sets Rep–Range targets per ProductRange and calendar period.
///     Blank means no target is set (no row stored), never zero. Archived ranges stay readable when selected or
///     when they hold targets for the requested period, but cannot be edited.
/// </summary>
internal sealed class RepRangeTargetStore(
    OrderingDbContext db,
    TargetRepFilter repFilter,
    RepStore repStore,
    BusinessCalendar calendar,
    TimeProvider timeProvider)
{
    private sealed record StoredTarget(string RepId, decimal? ValueTarget, decimal? UnitsTarget);

    public async Task<RepRangeTargetSheet?> ReadSheetAsync(
        string managerId,
        IReadOnlyList<StaffMember> currentReps,
        int? requestedRangeId,
        TargetPeriod? requestedPeriod,
        bool everywhere,
        CancellationToken cancellationToken = default)
    {
        DateOnly today = calendar.Today;
        TargetPeriod period = requestedPeriod ?? TargetPeriod.CurrentQuarter(today);
        TargetPeriod? prior = period.Previous();
        (IReadOnlyList<ScopeArea> area, List<StaffMember> reps) =
            await repFilter.ReadScopeAsync(managerId, currentReps, everywhere, cancellationToken);
        string[] repIds = [.. reps.Select(rep => rep.Id)];

        if (requestedRangeId is { } checkId &&
            !await db.ProductRanges.AsNoTracking().AnyAsync(r => r.Id == checkId, cancellationToken))
            return null;

        var rawRanges = await db.ProductRanges.AsNoTracking()
            .Where(r => !r.IsArchived ||
                r.Id == requestedRangeId ||
                (repIds.Length > 0 && db.RepRangeTargets.Any(t =>
                    t.RangeId == r.Id &&
                    t.PeriodKind == period.Kind &&
                    t.Year == period.Year &&
                    t.PeriodNumber == period.Number &&
                    repIds.Contains(t.RepId))))
            .OrderBy(r => r.IsArchived)
            .ThenBy(r => r.NormalizedName)
            .ThenBy(r => r.Id)
            .Select(r => new { r.Id, r.Name, ProductCount = r.Products.Count, r.IsArchived })
            .ToListAsync(cancellationToken);

        Dictionary<int, int> targetedCounts = repIds.Length == 0 || rawRanges.Count == 0
            ? []
            : (await db.RepRangeTargets.AsNoTracking()
                .Where(t => repIds.Contains(t.RepId) &&
                    t.PeriodKind == period.Kind &&
                    t.Year == period.Year &&
                    t.PeriodNumber == period.Number)
                .Select(t => t.RangeId)
                .ToListAsync(cancellationToken))
            .GroupBy(id => id)
            .ToDictionary(g => g.Key, g => g.Count());

        List<TargetRangeOption> ranges =
        [
            .. rawRanges.Select(r => new TargetRangeOption(
                r.Id, r.Name, r.ProductCount, r.IsArchived, targetedCounts.GetValueOrDefault(r.Id)))
        ];

        TargetRangeOption? selected = requestedRangeId is { } chosenId
            ? ranges.Single(r => r.Id == chosenId)
            : ranges.FirstOrDefault(r => !r.IsArchived) ?? ranges.FirstOrDefault();

        if (selected is null)
        {
            return new RepRangeTargetSheet(
                TargetPeriodInfo.From(period, today), area, everywhere, ranges, null, [], false, 0, 0);
        }

        Dictionary<string, StoredTarget> currentMap = [];
        Dictionary<string, StoredTarget> priorMap = [];
        if (repIds.Length > 0)
        {
            var rows = await db.RepRangeTargets.AsNoTracking()
                .Where(t => t.RangeId == selected.Id &&
                    repIds.Contains(t.RepId) &&
                    t.PeriodKind == period.Kind &&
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

        return new RepRangeTargetSheet(
            TargetPeriodInfo.From(period, today),
            area,
            everywhere,
            ranges,
            selected,
            targetRows,
            !selected.IsArchived && prior is not null && priorMap.Count > 0,
            priorMap.Count,
            currentMap.Count);
    }

    public async Task<SaveRepRangeResult> SaveAsync(
        string managerId,
        IReadOnlyList<StaffMember> currentReps,
        int rangeId,
        TargetPeriod period,
        IReadOnlyList<RepTargetEntry> entries,
        CancellationToken cancellationToken = default)
    {
        var range = await db.ProductRanges.AsNoTracking()
            .Where(r => r.Id == rangeId)
            .Select(r => new { r.Id, r.Name, r.IsArchived })
            .SingleOrDefaultAsync(cancellationToken);
        if (range is null)
            return new SaveRepRangeResult(SaveRepRangeStatus.UnknownRange);
        if (range.IsArchived)
            return new SaveRepRangeResult(SaveRepRangeStatus.ArchivedRange);

        Dictionary<string, StaffMember> membersById = currentReps.ToDictionary(r => r.Id, StringComparer.Ordinal);
        foreach (RepTargetEntry entry in entries)
        {
            if (!membersById.ContainsKey(entry.RepId))
                return new SaveRepRangeResult(SaveRepRangeStatus.UnknownRep);
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        string[] repIds = [.. entries.Select(e => e.RepId)];

        SavedRepRangeTargets saved = await db.InSerializableTransactionAsync(async cancellation =>
        {
            foreach (RepTargetEntry entry in entries.Where(e => e.ValueTarget is not null || e.UnitsTarget is not null))
                await repStore.SaveAsync(membersById[entry.RepId], cancellation);

            Dictionary<string, RepRangeTarget> existing = repIds.Length == 0
                ? []
                : await db.RepRangeTargets
                    .Where(t => t.RangeId == rangeId &&
                        repIds.Contains(t.RepId) &&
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
                    if (existing.TryGetValue(entry.RepId, out RepRangeTarget? toRemove))
                    {
                        db.RepRangeTargets.Remove(toRemove);
                        clearedCount++;
                    }
                    continue;
                }

                if (existing.TryGetValue(entry.RepId, out RepRangeTarget? current))
                {
                    current.ValueTarget = entry.ValueTarget;
                    current.UnitsTarget = entry.UnitsTarget;
                    current.UpdatedAtUtc = now;
                    current.UpdatedById = managerId;
                }
                else
                {
                    db.RepRangeTargets.Add(new RepRangeTarget
                    {
                        RepId = entry.RepId,
                        RangeId = rangeId,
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
            return new SavedRepRangeTargets(range.Id, range.Name, period.Code, savedCount, clearedCount);
        }, cancellationToken);

        return new SaveRepRangeResult(SaveRepRangeStatus.Saved, saved);
    }

    public async Task<CarryForwardRangeResult> CarryForwardAsync(
        string managerId,
        IReadOnlyList<StaffMember> currentReps,
        int rangeId,
        TargetPeriod period,
        IReadOnlyList<string>? repIds,
        bool everywhere,
        CancellationToken cancellationToken = default)
    {
        var range = await db.ProductRanges.AsNoTracking()
            .Where(r => r.Id == rangeId)
            .Select(r => new { r.Id, r.Name, r.IsArchived })
            .SingleOrDefaultAsync(cancellationToken);
        if (range is null)
            return new CarryForwardRangeResult(CarryForwardRangeStatus.UnknownRange);
        if (range.IsArchived)
            return new CarryForwardRangeResult(CarryForwardRangeStatus.ArchivedRange);

        if (period.Previous() is not { } prior)
            return new CarryForwardRangeResult(CarryForwardRangeStatus.NoPriorTargets, range.Name);

        (bool ok, List<StaffMember> targets) =
            await repFilter.ResolveTargetsAsync(managerId, currentReps, repIds, everywhere, cancellationToken);
        if (!ok)
            return new CarryForwardRangeResult(CarryForwardRangeStatus.UnknownRep);
        if (targets.Count == 0)
            return new CarryForwardRangeResult(CarryForwardRangeStatus.NoPriorTargets, range.Name);

        string[] targetIds = [.. targets.Select(t => t.Id)];
        DateTimeOffset now = timeProvider.GetUtcNow();

        return await db.InSerializableTransactionAsync(async cancellation =>
        {
            Dictionary<string, StoredTarget> priorMap = await db.RepRangeTargets.AsNoTracking()
                .Where(t => t.RangeId == rangeId &&
                    targetIds.Contains(t.RepId) &&
                    t.PeriodKind == prior.Kind &&
                    t.Year == prior.Year &&
                    t.PeriodNumber == prior.Number)
                .ToDictionaryAsync(
                    t => t.RepId,
                    t => new StoredTarget(t.RepId, t.ValueTarget, t.UnitsTarget),
                    StringComparer.Ordinal,
                    cancellation);

            if (priorMap.Count == 0)
                return new CarryForwardRangeResult(CarryForwardRangeStatus.NoPriorTargets, range.Name);

            foreach (StaffMember member in targets.Where(m => priorMap.ContainsKey(m.Id)))
                await repStore.SaveAsync(member, cancellation);

            Dictionary<string, RepRangeTarget> existing = await db.RepRangeTargets
                .Where(t => t.RangeId == rangeId &&
                    targetIds.Contains(t.RepId) &&
                    t.PeriodKind == period.Kind &&
                    t.Year == period.Year &&
                    t.PeriodNumber == period.Number)
                .ToDictionaryAsync(t => t.RepId, StringComparer.Ordinal, cancellation);

            foreach (StaffMember member in targets)
            {
                if (!priorMap.TryGetValue(member.Id, out StoredTarget? source))
                {
                    if (existing.TryGetValue(member.Id, out RepRangeTarget? toRemove))
                        db.RepRangeTargets.Remove(toRemove);
                    continue;
                }

                if (existing.TryGetValue(member.Id, out RepRangeTarget? current))
                {
                    current.ValueTarget = source.ValueTarget;
                    current.UnitsTarget = source.UnitsTarget;
                    current.UpdatedAtUtc = now;
                    current.UpdatedById = managerId;
                }
                else
                {
                    db.RepRangeTargets.Add(new RepRangeTarget
                    {
                        RepId = member.Id,
                        RangeId = rangeId,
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
            return new CarryForwardRangeResult(
                CarryForwardRangeStatus.Copied, range.Name, prior.Code, prior.Title, priorMap.Count);
        }, cancellationToken);
    }
}

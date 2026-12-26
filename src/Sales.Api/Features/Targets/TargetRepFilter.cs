using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Targets;

/// <summary>
///     Shared manager-area rep scoping for all target screens (M-12): keeps reps owning an open, non-prospect
///     location in the manager's chosen area when limited to "My area", honoring PL-007 and Visits.cshtml rules.
/// </summary>
internal sealed class TargetRepFilter(OrderingDbContext db, ManagedAreaStore areas)
{
    public async Task<(IReadOnlyList<ScopeArea> Area, List<StaffMember> Reps)> ReadScopeAsync(
        string managerId,
        IReadOnlyList<StaffMember> currentReps,
        bool everywhere,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ScopeArea> area = await areas.ListAsync(managerId, cancellationToken);
        bool isLimited = area.Count > 0 && !everywhere;
        IEnumerable<StaffMember> filtered = currentReps;
        if (isLimited)
        {
            IQueryable<Location> own = areas.In(
                managerId,
                db.Locations.AsNoTracking().Where(l => !l.Customer.IsProspect).NotClosedForGood());
            HashSet<string> ownRepIds =
            [
                .. await db.OwnersNow()
                    .Where(owner => owner.RepId != null && own.Any(l => l.Id == owner.Location.Id))
                    .Select(owner => owner.RepId!)
                    .Distinct()
                    .ToListAsync(cancellationToken)
            ];
            filtered = filtered.Where(rep => ownRepIds.Contains(rep.Id));
        }

        List<StaffMember> sorted =
        [
            .. filtered
                .OrderBy(rep => rep.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(rep => rep.Id, StringComparer.Ordinal)
        ];
        return (area, sorted);
    }

    public async Task<(bool Ok, List<StaffMember> Reps)> ResolveTargetsAsync(
        string managerId,
        IReadOnlyList<StaffMember> currentReps,
        IReadOnlyList<string>? repIds,
        bool everywhere,
        CancellationToken cancellationToken = default)
    {
        if (repIds is { Count: > 0 })
        {
            Dictionary<string, StaffMember> membersById = currentReps.ToDictionary(r => r.Id, StringComparer.Ordinal);
            List<StaffMember> targets = [];
            foreach (string id in repIds.Distinct(StringComparer.Ordinal))
            {
                if (!membersById.TryGetValue(id, out StaffMember? member))
                    return (false, []);
                targets.Add(member);
            }

            return (true, targets);
        }

        (_, List<StaffMember> scoped) = await ReadScopeAsync(managerId, currentReps, everywhere, cancellationToken);
        return (true, scoped);
    }
}

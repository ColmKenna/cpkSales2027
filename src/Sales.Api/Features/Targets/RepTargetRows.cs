using Microsoft.EntityFrameworkCore;
using Sales.Api.Auth;

namespace Sales.Api.Features.Targets;

internal sealed record RepPeriodTarget(string RepId, int Year, int Number, decimal? Value, decimal? Units);

internal sealed record RepTargetRows(List<RepTargetRow> Rows, int PriorCount, int CurrentCount)
{
    internal static async Task<RepTargetRows> ReadAsync(
        IQueryable<RepPeriodTarget> targets, IReadOnlyList<StaffMember> reps, TargetPeriod period, CancellationToken token)
    {
        if (reps.Count == 0)
            return new RepTargetRows([], 0, 0);

        Dictionary<string, RepPeriodTarget> current = [], previous = [];
        foreach (var target in await targets.ToListAsync(token))
        {
            var map = target.Year == period.Year && target.Number == period.Number ? current : previous;
            map[target.RepId] = target;
        }

        return new RepTargetRows([.. reps.Select(Row)], previous.Count, current.Count);

        RepTargetRow Row(StaffMember rep)
        {
            current.TryGetValue(rep.Id, out var now);
            previous.TryGetValue(rep.Id, out var before);
            return new RepTargetRow(rep.Id, rep.Name, rep.Email, now?.Value, now?.Units, before?.Value, before?.Units);
        }
    }
}

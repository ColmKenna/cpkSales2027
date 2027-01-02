using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;

namespace Sales.Api.Features.Coverage;

/// <summary>A range that a rep has or could have.</summary>
internal sealed record RangeChoice(int Id, string Name, bool IsArchived, bool IsAssigned);

/// <summary>Reads and replaces the ranges that are assigned to reps. A change counts from the rep's next request.</summary>
internal sealed class AssignedRangeStore(OrderingDbContext db)
{
    /// <summary>Returns the names of the active ranges that each rep has, by rep id. A rep without any has every range.</summary>
    public async Task<ILookup<string, string>> ListActiveAsync(CancellationToken cancellationToken = default)
    {
        var assigned = await db.AssignedRanges.AsNoTracking()
            .Where(a => !a.Range.IsArchived)
            .OrderBy(a => a.Range.NormalizedName)
            .Select(a => new { a.RepId, a.Range.Name })
            .ToListAsync(cancellationToken);
        return assigned.ToLookup(a => a.RepId, a => a.Name, StringComparer.Ordinal);
    }

    /// <summary>Lists every active range by name, and the archived ones that the rep still has.</summary>
    public async Task<IReadOnlyList<RangeChoice>> ListForRepAsync(
        string repId, CancellationToken cancellationToken = default) =>
        await db.ProductRanges.AsNoTracking()
            .Where(range => !range.IsArchived ||
                db.AssignedRanges.Any(a => a.RepId == repId && a.RangeId == range.Id))
            .OrderBy(range => range.NormalizedName)
            .ThenBy(range => range.Id)
            .Select(range => new RangeChoice(
                range.Id,
                range.Name,
                range.IsArchived,
                db.AssignedRanges.Any(a => a.RepId == repId && a.RangeId == range.Id)))
            .ToListAsync(cancellationToken);

    /// <summary>
    ///     Replaces all of a saved rep's ranges. Returns false, and saves nothing, when the rep no longer has the ones that
    ///     the caller saw, or when one that is new to the rep is not an active range. Saving what is there already always
    ///     works.
    /// </summary>
    public Task<bool> SetAsync(
        string repId,
        IReadOnlyCollection<int> rangeIds,
        IReadOnlyCollection<int> replaces,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            HashSet<int> saved =
            [
                .. await db.AssignedRanges.Where(a => a.RepId == repId).Select(a => a.RangeId).ToListAsync(cancellation)
            ];
            if (saved.SetEquals(rangeIds))
                return true;
            if (!saved.SetEquals(replaces))
                return false;

            // Compared here and not in the query, so that the size of a request does not matter to the database.
            int[] added = [.. rangeIds.Except(saved)];
            if (added.Length > 0)
            {
                List<int> active = await db.ProductRanges
                    .Where(range => !range.IsArchived)
                    .Select(range => range.Id)
                    .ToListAsync(cancellation);
                if (added.Except(active).Any())
                    return false;
            }

            db.AssignedRanges.RemoveRange(saved.Except(rangeIds).Select(Assign));
            db.AssignedRanges.AddRange(added.Select(Assign));
            await db.SaveChangesAsync(cancellation);
            return true;

            AssignedRange Assign(int rangeId) => new() { RepId = repId, RangeId = rangeId };
        }, cancellationToken);
}

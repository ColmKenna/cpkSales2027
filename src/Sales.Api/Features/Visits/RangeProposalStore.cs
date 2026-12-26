using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <param name="IsArchived">Whether the range is archived now. It was active when a rep proposed to assign it.</param>
internal sealed record ProposedRange(int Id, string Name, bool IsArchived);

/// <summary>A proposal that waits for Head Office.</summary>
/// <param name="ProposedAt">In the reps' local time.</param>
/// <param name="Location">The Master Location, whose branches the ranges are for too.</param>
/// <param name="Assign">By name.</param>
/// <param name="Remove">By name.</param>
internal sealed record WaitingRangeProposal(
    int Id,
    DateTimeOffset ProposedAt,
    string RepName,
    CustomerSummary Customer,
    LocationSummary Location,
    IReadOnlyList<ProposedRange> Assign,
    IReadOnlyList<ProposedRange> Remove);

/// <param name="Count">How many wait, which can be more than are listed.</param>
/// <param name="Items">Oldest first.</param>
internal sealed record WaitingRangeProposals(int Count, IReadOnlyList<WaitingRangeProposal> Items);

/// <summary>Reads the range proposals that Head Office has still to decide.</summary>
internal sealed class RangeProposalStore(OrderingDbContext db)
{
    /// <summary>The worklist shows this many. The next ones follow when these are decided.</summary>
    public const int MaxListed = 50;

    public async Task<WaitingRangeProposals> ListWaitingAsync(CancellationToken cancellationToken = default)
    {
        IQueryable<RangeProposal> waiting = db.RangeProposals.AsNoTracking().Where(p => p.DecidedAtUtc == null);
        var rows = await waiting
            .OrderBy(p => p.Call.CapturedAtUtc)
            .ThenBy(p => p.Id)
            .Take(MaxListed)
            .Select(p => new
            {
                p.Id,
                p.Call.CapturedAtUtc,
                RepName = p.Call.Rep.Name,
                Customer = new CustomerSummary(p.Call.Location.CustomerId, p.Call.Location.Customer.Name),
                Location = new LocationSummary(
                    p.Call.LocationId,
                    p.Call.Location.Name,
                    new TownSummary(
                        p.Call.Location.TownId,
                        p.Call.Location.Town.Name,
                        p.Call.Location.Town.County.Name,
                        p.Call.Location.Town.County.Region.Name),
                    p.Call.Location.PermanentClosures.Any(c => c.ReopenedAtUtc == null)),
                Changes = p.Changes
                    .OrderBy(change => change.Range.NormalizedName)
                    .ThenBy(change => change.RangeId)
                    .Select(change => new
                    {
                        change.Kind, Range = new ProposedRange(change.RangeId, change.Range.Name, change.Range.IsArchived)
                    })
                    .ToList()
            })
            .ToListAsync(cancellationToken);
        return new WaitingRangeProposals(
            rows.Count < MaxListed ? rows.Count : await waiting.CountAsync(cancellationToken),
            [
                .. rows.Select(row => new WaitingRangeProposal(
                    row.Id,
                    BusinessCalendar.ToLocal(row.CapturedAtUtc),
                    row.RepName,
                    row.Customer,
                    row.Location,
                    [.. row.Changes.Where(change => change.Kind == RangeChangeKind.Assign).Select(change => change.Range)],
                    [.. row.Changes.Where(change => change.Kind == RangeChangeKind.Remove).Select(change => change.Range)]))
            ]);
    }
}

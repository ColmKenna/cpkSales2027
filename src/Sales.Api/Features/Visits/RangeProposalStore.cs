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

/// <summary>One range of a proposal, and what Head Office decided about it.</summary>
/// <param name="IsConfirmed">Null while they have not decided.</param>
/// <param name="RejectionReason">Null unless they rejected it.</param>
internal sealed record RangeProposalChange(
    ProposedRange Range, RangeChangeKind Kind, bool? IsConfirmed, string? RejectionReason);

/// <summary>A proposal with what Head Office needs to decide it, or what they decided. Times are in the reps' local time.</summary>
/// <param name="Location">The Master Location, whose branches the ranges are for too.</param>
/// <param name="Branches">How many branches it has that are not closed for good.</param>
/// <param name="DecidedAt">Null while it waits.</param>
/// <param name="Changes">The ranges to assign first, each group by name.</param>
/// <param name="AgreedRanges">What the chain has now, oldest first.</param>
internal sealed record RangeProposalDetails(
    int Id,
    DateTimeOffset ProposedAt,
    string RepName,
    CustomerSummary Customer,
    LocationSummary Location,
    int Branches,
    RangeProposalStatus Status,
    DateTimeOffset? DecidedAt,
    IReadOnlyList<RangeProposalChange> Changes,
    IReadOnlyList<ProposedRange> AgreedRanges);

/// <summary>What Head Office decides about one range of a proposal.</summary>
/// <param name="RejectionReason">Given when the change is rejected, and null when it is confirmed.</param>
internal sealed record RangeDecision(int RangeId, bool IsConfirmed, string? RejectionReason);

internal enum DecideProposalStatus
{
    Decided,
    NotFound,

    /// <summary>
    ///     Somebody else decided it differently, its rep took a change off, or a range to assign was archived since.
    /// </summary>
    Changed
}

/// <summary>Reads the range proposals that reps sent to Head Office, and records what Head Office decides.</summary>
internal sealed class RangeProposalStore(OrderingDbContext db, TimeProvider timeProvider)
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

    /// <summary>Reads a proposal, decided or not. Returns null when there is none, also after its rep took every change off.</summary>
    public async Task<RangeProposalDetails?> FindAsync(int proposalId, CancellationToken cancellationToken = default)
    {
        var row = await db.RangeProposals.AsNoTracking()
            .Where(p => p.Id == proposalId)
            .Select(p => new
            {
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
                p.DecidedAtUtc,
                Changes = p.Changes
                    .OrderBy(change => change.Kind)
                    .ThenBy(change => change.Range.NormalizedName)
                    .ThenBy(change => change.RangeId)
                    .Select(change => new RangeProposalChange(
                        new ProposedRange(change.RangeId, change.Range.Name, change.Range.IsArchived),
                        change.Kind,
                        change.IsConfirmed,
                        change.RejectionReason))
                    .ToList()
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null)
            return null;

        int branches = await db.Locations.NotClosedForGood()
            .CountAsync(l => l.MasterLocationId == row.Location.Id, cancellationToken);
        List<ProposedRange> agreed = await db.AgreedRanges.AsNoTracking()
            .Where(a => a.MasterLocationId == row.Location.Id)
            .OrderBy(a => a.AgreedAtUtc)
            .ThenBy(a => a.Range.NormalizedName)
            .ThenBy(a => a.RangeId)
            .Select(a => new ProposedRange(a.RangeId, a.Range.Name, a.Range.IsArchived))
            .ToListAsync(cancellationToken);
        return new RangeProposalDetails(
            proposalId,
            BusinessCalendar.ToLocal(row.CapturedAtUtc),
            row.RepName,
            row.Customer,
            row.Location,
            branches,
            RangeProposal.StatusOf([.. row.Changes.Select(change => change.IsConfirmed)]),
            row.DecidedAtUtc is { } decidedAt ? BusinessCalendar.ToLocal(decidedAt) : null,
            row.Changes,
            agreed);
    }

    /// <summary>
    ///     Decides every change of a proposal at once. The chain has the confirmed ranges, and no longer has the ones
    ///     whose removal is confirmed, from then on. Sending the same decision again succeeds without changing anything.
    /// </summary>
    /// <param name="userId">The Head Office user who decides.</param>
    /// <param name="decisions">One for each change that the user saw, each range once.</param>
    public async Task<DecideProposalStatus> DecideAsync(
        int proposalId,
        string userId,
        IReadOnlyCollection<RangeDecision> decisions,
        CancellationToken cancellationToken = default)
    {
        while (true)
        {
            db.ChangeTracker.Clear();
            RangeProposal? proposal = await db.RangeProposals
                .Include(p => p.Call)
                .Include(p => p.Changes).ThenInclude(change => change.Range)
                .AsSingleQuery()
                .SingleOrDefaultAsync(p => p.Id == proposalId, cancellationToken);
            if (proposal is null)
                return DecideProposalStatus.NotFound;
            if (proposal.DecidedAtUtc is not null)
                return proposal.Changes
                    .Select(change => new RangeDecision(change.RangeId, change.IsConfirmed == true, change.RejectionReason))
                    .ToHashSet().SetEquals(decisions)
                    ? DecideProposalStatus.Decided
                    : DecideProposalStatus.Changed;

            Dictionary<int, RangeDecision> byRange = decisions.ToDictionary(decision => decision.RangeId);
            if (!byRange.Keys.ToHashSet().SetEquals(proposal.Changes.Select(change => change.RangeId)) ||
                proposal.Changes.Any(change => change is { Kind: RangeChangeKind.Assign, Range.IsArchived: true } &&
                    byRange[change.RangeId].IsConfirmed))
                return DecideProposalStatus.Changed;

            await ApplyAsync(proposal, userId, byRange, cancellationToken);
            int revision = proposal.Call.Revision++;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return DecideProposalStatus.Decided;
            }
            catch (DbUpdateException) when (!cancellationToken.IsCancellationRequested)
            {
                // Another decision or the rep's correction was saved first. The next look finds that it is the same
                // decision, refuses, or tries again.
                int callId = proposal.CallId;
                if (await db.Calls.Where(call => call.Id == callId).Select(call => call.Revision)
                        .SingleAsync(cancellationToken) == revision)
                    throw;
            }
        }
    }

    private async Task ApplyAsync(
        RangeProposal proposal,
        string userId,
        Dictionary<int, RangeDecision> decisions,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        (proposal.DecidedAtUtc, proposal.DecidedById) = (now, userId);
        int masterId = proposal.Call.LocationId;
        Dictionary<int, AgreedRange> agreed = await db.AgreedRanges
            .Where(a => a.MasterLocationId == masterId)
            .ToDictionaryAsync(a => a.RangeId, cancellationToken);
        foreach (ProposedRangeChange change in proposal.Changes)
        {
            RangeDecision decision = decisions[change.RangeId];
            (change.IsConfirmed, change.RejectionReason) = (decision.IsConfirmed, decision.RejectionReason);
            if (!decision.IsConfirmed)
                continue;

            AgreedRange? existing = agreed.GetValueOrDefault(change.RangeId);
            if (change.Kind == RangeChangeKind.Remove && existing is not null)
                db.AgreedRanges.Remove(existing);
            else if (change.Kind == RangeChangeKind.Assign && existing is null)
                db.AgreedRanges.Add(new AgreedRange
                {
                    MasterLocationId = masterId, RangeId = change.RangeId, AgreedAtUtc = now
                });
        }
    }
}

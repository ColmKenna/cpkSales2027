using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints that Head Office uses to list the range proposals that wait, and to decide them.</summary>
internal static class RangeProposalEndpoints
{
    private sealed record DecideProposal(RangeDecisionRequest?[]? Decisions);

    /// <param name="IsConfirmed">Required, so that leaving it out does not reject the change.</param>
    private sealed record RangeDecisionRequest(int RangeId, bool? IsConfirmed, string? RejectionReason);

    public static void MapRangeProposalEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder proposals = headOffice.MapGroup("/range-proposals");
        proposals.MapGet("/", async (RangeProposalStore store, CancellationToken cancellationToken) =>
            Results.Ok(await store.ListWaitingAsync(cancellationToken)));
        proposals.MapGet("/{proposalId:int}", FindAsync);
        proposals.MapPost("/{proposalId:int}/decision", DecideAsync);
    }

    private static async Task<IResult> FindAsync(
        int proposalId, RangeProposalStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(proposalId, cancellationToken) is { } proposal ? Results.Ok(proposal) : Results.NotFound();

    /// <summary>Answers 409 when the proposal is not what the caller decided about any more.</summary>
    private static async Task<IResult> DecideAsync(
        int proposalId,
        DecideProposal request,
        ClaimsPrincipal user,
        RangeProposalStore store,
        CancellationToken cancellationToken)
    {
        List<RangeDecision> decisions = [];
        foreach (RangeDecisionRequest? decision in request.Decisions ?? [])
        {
            if (decision?.IsConfirmed is not { } isConfirmed)
                return Refuse("Confirm or reject each range.");
            string? reason = isConfirmed ? null : decision.RejectionReason?.Trim();
            if (!isConfirmed && reason is not { Length: > 0 and <= CallLimits.MaxRejectionReasonLength })
                return Refuse(
                    $"Give a reason of up to {CallLimits.MaxRejectionReasonLength} characters for each range that you reject.");
            decisions.Add(new RangeDecision(decision.RangeId, isConfirmed, reason));
        }

        if (decisions.Count == 0 || decisions.DistinctBy(decision => decision.RangeId).Count() != decisions.Count)
            return Refuse("Decide each range once.");

        return await store.DecideAsync(proposalId, user.FindFirstValue("sub")!, decisions, cancellationToken) switch
        {
            DecideProposalStatus.Decided => await FindAsync(proposalId, store, cancellationToken),
            DecideProposalStatus.NotFound => Results.NotFound(),
            _ => Results.Conflict()
        };
    }

    private static IResult Refuse(string message) => Results.ValidationProblem(
        new Dictionary<string, string[]> { [nameof(DecideProposal.Decisions)] = [message] });
}

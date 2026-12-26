using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints behind a rep's weekly Cycle End Digest.</summary>
internal static class CycleEndEndpoints
{
    /// <summary>More visits than a rep has open, so a request with more is a mistake.</summary>
    private const int MaxVisits = 5000;

    /// <param name="OnlyWaiting">Whether to skip the visits that have a decision by now.</param>
    private sealed record SettleVisits(VisitSettlement[]? Visits, bool OnlyWaiting);

    public static void MapCycleEndEndpoints(this RouteGroupBuilder rep)
    {
        RouteGroupBuilder digest = rep.MapGroup("/cycle-end");
        digest.MapGet("/", ReadAsync);
        digest.MapPut("/", SettleAsync);
    }

    private static async Task<IResult> ReadAsync(
        ClaimsPrincipal user, CycleEndStore store, CancellationToken cancellationToken) =>
        Results.Ok(await store.ReadAsync(user.FindFirstValue("sub")!, cancellationToken));

    private static async Task<IResult> SettleAsync(
        SettleVisits request, ClaimsPrincipal user, CycleEndStore store, CancellationToken cancellationToken)
    {
        if (request.Visits is not { Length: > 0 and <= MaxVisits } visits ||
            Array.Exists(visits, visit => visit is null || !Enum.IsDefined(visit.Decision)) ||
            visits.DistinctBy(visit => visit.VisitId).Count() != visits.Length)
            return Refuse("Choose what happens to each visit, once.");

        VisitSettlement[] cleaned =
        [
            .. visits.Select(visit => visit with
            {
                Reason = visit.Decision == CycleEndDecision.Missed && !string.IsNullOrWhiteSpace(visit.Reason)
                    ? visit.Reason.Trim()
                    : null
            })
        ];
        return Array.Exists(cleaned, visit => visit.Reason?.Length > CycleEndRules.MaxReasonLength)
            ? Refuse($"A reason can have at most {CycleEndRules.MaxReasonLength} characters.")
            : Results.Ok(await store.SettleAsync(
                user.FindFirstValue("sub")!, cleaned, request.OnlyWaiting, cancellationToken));
    }

    private static IResult Refuse(string problem) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(SettleVisits.Visits)] = [problem] });
}

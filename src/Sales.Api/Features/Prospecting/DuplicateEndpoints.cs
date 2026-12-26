using System.Security.Claims;

namespace Sales.Api.Features.Prospecting;

/// <summary>The endpoints that Head Office uses to list the prospects that are likely duplicates, and to decide them.</summary>
internal static class DuplicateEndpoints
{
    private sealed record DecideDuplicate(
        DuplicateOutcome? Outcome, int[]? SeenMatchIds, int? MatchId, string? OwnerId, int? KeptProspectId);

    public static void MapDuplicateEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder duplicates = headOffice.MapGroup("/duplicates");
        duplicates.MapGet("/", async (DuplicateStore store, CancellationToken cancellationToken) =>
            Results.Ok(await store.ListWaitingAsync(cancellationToken)));
        duplicates.MapGet("/{prospectId:int}", FindAsync);
        duplicates.MapPost("/{prospectId:int}/decision", DecideAsync);
    }

    private static async Task<IResult> FindAsync(
        int prospectId, DuplicateStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(prospectId, cancellationToken) is { } review ? Results.Ok(review) : Results.NotFound();

    /// <summary>Answers 409 when the prospect or its matches are not what the caller decided about any more.</summary>
    private static async Task<IResult> DecideAsync(
        int prospectId,
        DecideDuplicate request,
        ClaimsPrincipal user,
        DuplicateStore store,
        CancellationToken cancellationToken)
    {
        if (request is not { Outcome: { } outcome, SeenMatchIds: { Length: > 0 } seen } || !Enum.IsDefined(outcome) ||
            request.MatchId is null != (outcome == DuplicateOutcome.New) ||
            request.KeptProspectId is null != (outcome != DuplicateOutcome.Merged))
            return Results.BadRequest();

        return await store.DecideAsync(
                prospectId,
                user.FindFirstValue("sub")!,
                new DuplicateDecision(outcome, seen, request.MatchId, request.OwnerId, request.KeptProspectId),
                cancellationToken) switch
        {
            DecideDuplicateStatus.Decided => await FindAsync(prospectId, store, cancellationToken),
            DecideDuplicateStatus.NotFound => Results.NotFound(),
            _ => Results.Conflict()
        };
    }
}

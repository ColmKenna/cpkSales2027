namespace Sales.Api.Features.Visits;

/// <summary>The endpoint that lists the range proposals on Head Office's worklist.</summary>
internal static class RangeProposalEndpoints
{
    public static void MapRangeProposalEndpoints(this RouteGroupBuilder headOffice) =>
        headOffice.MapGet("/range-proposals", async (RangeProposalStore store, CancellationToken cancellationToken) =>
            Results.Ok(await store.ListWaitingAsync(cancellationToken)));
}

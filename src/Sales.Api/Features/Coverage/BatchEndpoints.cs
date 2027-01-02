using System.Security.Claims;
using Sales.Api.Auth;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Coverage;

/// <summary>The endpoints a Sales Manager uses to reassign locations as a named batch and to see earlier batches.</summary>
internal static class BatchEndpoints
{
    /// <summary>Who locations can come from and go to. Found is null until a rep who holds something is chosen.</summary>
    private sealed record BatchForm(
        IReadOnlyList<StaffMember> Holders,
        IReadOnlyList<StaffMember> Reps,
        StaffMember? From,
        ReassignableLocations? Found);

    /// <param name="LeaveVisitsAt">
    ///     The locations whose open visits stay with the first rep. Null or empty when they all move.
    /// </param>
    private sealed record NewBatch(
        string? Name, string? FromRepId, string? ToRepId, int[]? LocationIds, int[]? LeaveVisitsAt);

    private sealed record SavedBatch(int Id, StaffMember To);

    /// <param name="LeaveVisitsAt">
    ///     The locations whose open visits stay with the rep who has them now, or null when nobody was asked.
    /// </param>
    private sealed record NewReversal(string[]? Keys, int[]? LeaveVisitsAt);

    public static void MapBatchEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder batches = manager.MapGroup("/territories/batches");
        batches.MapGet("/", ListAsync);
        batches.MapGet("/{id:int}", FindAsync);
        batches.MapGet("/new", FindLocationsAsync);
        batches.MapPost("/", ReassignAsync);
        batches.MapGet("/{id:int}/reversal", PreviewReversalAsync);
        batches.MapPost("/{id:int}/reversal", ReverseAsync);
    }

    private static async Task<IResult> ListAsync(int? after, BatchStore store, CancellationToken cancellationToken)
    {
        BatchPage page = await store.ListAsync(after, cancellationToken);
        return Results.Ok(page with { Items = [.. page.Items.Select(ToLocal)] });
    }

    private static async Task<IResult> FindAsync(int id, BatchStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(id, cancellationToken) is { } details
            ? Results.Ok(details with
            {
                Batch = ToLocal(details.Batch),
                Reversals =
                [
                    .. details.Reversals.Select(reversal =>
                        reversal with { At = BusinessCalendar.ToLocal(reversal.At) })
                ]
            })
            : Results.NotFound();

    private static async Task<IResult> FindLocationsAsync(
        string? fromRepId,
        [AsParameters] LocationFilter filter,
        HttpContext context,
        StaffRoleClient staff,
        TransferStore transfers,
        BatchStore store,
        CancellationToken cancellationToken)
    {
        if (filter.Search?.Length > CustomerDirectory.MaxNameLength)
            return Results.BadRequest();
        if (await StaffAuthorization.ReadRepsAsync(context, staff) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        IReadOnlyList<StaffMember> holders = await TransferEndpoints.ReadHoldersAsync(transfers, reps, cancellationToken);
        StaffMember? from = TransferEndpoints.Find(holders, fromRepId) ?? TransferEndpoints.Find(reps, fromRepId);
        return Results.Ok(new BatchForm(
            holders, reps, from,
            from is null ? null : await store.FindLocationsAsync(from.Id, filter, cancellationToken)));
    }

    private static async Task<IResult> ReassignAsync(
        NewBatch request,
        HttpContext context,
        StaffRoleClient staff,
        BatchStore store,
        CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, BatchLimits.MaxNameLength, out string name) is { } problem)
            return problem;
        if (request is not
            {
                FromRepId: { } fromRepId, LocationIds: { Length: > 0 and <= BatchLimits.MaxLocations } locationIds
            } || fromRepId == request.ToRepId)
            return Results.BadRequest();
        if (await StaffAuthorization.ReadRepsAsync(context, staff) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (TransferEndpoints.Find(reps, request.ToRepId) is not { } to)
            return ValidationProblems.SingleField(nameof(request.ToRepId), "Choose a current rep.");

        // Someone who is no longer a rep can't make a visit any more.
        HashSet<int> leaveVisitsAt = [.. request.LeaveVisitsAt ?? []];
        if (leaveVisitsAt.Count > 0 && TransferEndpoints.Find(reps, fromRepId) is null)
            return ValidationProblems.SingleField(nameof(request.LeaveVisitsAt), TransferEndpoints.NotARepText);

        return await store.ReassignAsync(
            name, fromRepId, to, locationIds, context.User.FindFirstValue("sub")!, leaveVisitsAt, cancellationToken) is { } id
            ? Results.Ok(new SavedBatch(id, to))
            : Results.Conflict();
    }

    private static async Task<IResult> PreviewReversalAsync(
        int id,
        HttpContext context,
        StaffRoleClient staff,
        BatchReversalStore store,
        CancellationToken cancellationToken)
    {
        if (await StaffAuthorization.ReadRepsAsync(context, staff) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        return await store.PreviewAsync(id, IdsOf(reps), cancellationToken) is { } returns
            ? Results.Ok(returns with { Batch = ToLocal(returns.Batch) })
            : Results.NotFound();
    }

    private static async Task<IResult> ReverseAsync(
        int id,
        NewReversal request,
        HttpContext context,
        StaffRoleClient staff,
        BatchReversalStore store,
        CancellationToken cancellationToken)
    {
        if (request.Keys is not { Length: > 0 and <= BatchLimits.MaxLocations } keys || Array.Exists(keys, key => key is null))
            return Results.BadRequest();
        if (await StaffAuthorization.ReadRepsAsync(context, staff) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        return await store.ReverseAsync(
            id,
            IdsOf(reps),
            keys,
            context.User.FindFirstValue("sub")!,
            request.LeaveVisitsAt?.ToHashSet(),
            cancellationToken) is { } returned
            ? Results.Ok(returned)
            : Results.Conflict();
    }

    private static HashSet<string> IdsOf(IReadOnlyList<StaffMember> reps) =>
        reps.Select(rep => rep.Id).ToHashSet(StringComparer.Ordinal);

    // Managers read the times as they were in Ireland.
    private static BatchSummary ToLocal(BatchSummary batch) => batch with { At = BusinessCalendar.ToLocal(batch.At) };
}

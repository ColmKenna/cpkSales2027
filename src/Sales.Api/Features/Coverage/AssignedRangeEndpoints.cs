using Sales.Api.Auth;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     The endpoints a Sales Manager uses to say which ranges each rep's order pad opens with. The identity server says
///     who the current reps are.
/// </summary>
internal static class AssignedRangeEndpoints
{
    private sealed record RepRanges(string Id, string Name, string? Email, IEnumerable<string> ActiveRanges);

    private sealed record RepRangeDetails(string Id, string Name, IReadOnlyList<RangeChoice> Ranges);

    private sealed record SetRanges(int[]? RangeIds, int[]? Replaces);

    public static IServiceCollection AddAssignedRangeFeature(this IServiceCollection services) =>
        services.AddScoped<AssignedRangeStore>();

    public static void MapAssignedRangeEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder assigned = manager.MapGroup("/assigned-ranges");
        assigned.MapGet("/", ListAsync);
        assigned.MapGet("/{repId}", FindAsync);
        assigned.MapPut("/{repId}", SetAsync);
    }

    private static async Task<IResult> ListAsync(
        HttpContext context, StaffRoleClient client, AssignedRangeStore store, CancellationToken cancellationToken)
    {
        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        ILookup<string, string> active = await store.ListActiveAsync(cancellationToken);
        return Results.Ok(reps.Select(rep => new RepRanges(rep.Id, rep.Name, rep.Email, active[rep.Id])));
    }

    private static async Task<IResult> FindAsync(
        string repId,
        HttpContext context,
        StaffRoleClient client,
        AssignedRangeStore store,
        CancellationToken cancellationToken)
    {
        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        return Find(reps, repId) is { } rep
            ? Results.Ok(await DescribeAsync(rep, store, cancellationToken))
            : Results.NotFound();
    }

    /// <summary>
    ///     Replaces the ranges that a rep has. Answers 409 when they are not the ones that the caller replaces, or when one
    ///     that the caller adds is not active.
    /// </summary>
    private static async Task<IResult> SetAsync(
        string repId,
        SetRanges request,
        HttpContext context,
        StaffRoleClient client,
        RepStore repStore,
        AssignedRangeStore store,
        CancellationToken cancellationToken)
    {
        if (request is not { RangeIds: { } rangeIds, Replaces: { } replaces })
            return ValidationProblems.SingleField(
                nameof(SetRanges.RangeIds), "Send the rep's ranges and the ones that they replace.");
        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (Find(reps, repId) is not { } rep)
            return Results.NotFound();

        await repStore.SaveAsync(rep, cancellationToken);
        return await store.SetAsync(rep.Id, rangeIds, replaces, cancellationToken)
            ? Results.Ok(await DescribeAsync(rep, store, cancellationToken))
            : Results.Conflict();
    }

    private static StaffMember? Find(IReadOnlyList<StaffMember> reps, string repId) =>
        reps.SingleOrDefault(rep => string.Equals(rep.Id, repId, StringComparison.Ordinal));

    private static async Task<RepRangeDetails> DescribeAsync(
        StaffMember rep, AssignedRangeStore store, CancellationToken cancellationToken) =>
        new(rep.Id, rep.Name, await store.ListForRepAsync(rep.Id, cancellationToken));
}

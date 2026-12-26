using Sales.Api.Auth;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Coverage;

/// <summary>The endpoints a Sales Manager uses to see what each rep covers and how that changed.</summary>
internal static class RepCoverageEndpoints
{
    private sealed record RepCoverageDetails(StaffMember Rep, bool IsCurrent, RepCoverage Coverage);

    public static void MapRepCoverageEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder reps = manager.MapGroup("/territories/reps");
        reps.MapGet("/", ListAsync);
        reps.MapGet("/{repId}", FindAsync);
    }

    private static async Task<IResult> ListAsync(
        HttpContext context, StaffRoleClient staff, RepCoverageStore store, CancellationToken cancellationToken) =>
        await StaffAuthorization.ReadRepsAsync(context, staff) is { } reps
            ? Results.Ok(await store.ListAsync(reps, cancellationToken))
            : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    private static async Task<IResult> FindAsync(
        string repId,
        bool? allChanges,
        HttpContext context,
        StaffRoleClient staff,
        RepCoverageStore store,
        CancellationToken cancellationToken)
    {
        if (await StaffAuthorization.ReadRepsAsync(context, staff) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        StaffMember? current = TransferEndpoints.Find(reps, repId);
        if ((current ?? await store.FindFormerAsync(repId, cancellationToken)) is not { } rep)
            return Results.NotFound();

        RepCoverage coverage = await store.ReadAsync(rep.Id, allChanges == true, cancellationToken);
        return Results.Ok(new RepCoverageDetails(rep, current is not null, ToLocal(coverage)));
    }

    // Managers read the times as they were in Ireland.
    private static RepCoverage ToLocal(RepCoverage coverage) => coverage with
    {
        Territories =
        [
            .. coverage.Territories.Select(held => held with { Since = BusinessCalendar.ToLocal(held.Since) })
        ],
        Specialists =
        [
            .. coverage.Specialists.Select(specialist =>
                specialist with { Assignment = SpecialistEndpoints.ToLocal(specialist.Assignment) })
        ],
        Changes = [.. coverage.Changes.Select(change => change with { At = BusinessCalendar.ToLocal(change.At) })]
    };
}

using System.Diagnostics;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sales.Api.Auth;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     Coverage service registration and the endpoints a Sales Manager uses to see and assign territories.
/// </summary>
internal static class CoverageEndpoints
{
    /// <summary>
    ///     A place that can be assigned. Path leads from its region to the place itself. Rep and Impact are
    ///     null until a rep is chosen.
    /// </summary>
    private sealed record AssignmentForm(
        IReadOnlyList<CoveredPlace> Path, IReadOnlyList<StaffMember> Reps, StaffMember? Rep, AssignmentImpact? Impact);

    private sealed record AssignedPlace(IReadOnlyList<CoveredPlace> Path, StaffMember Rep);

    /// <param name="Visits">What happens to the open visits. Null when nobody was asked.</param>
    private sealed record AssignRep(string? RepId, ExpectedMove[]? Moving, VisitChoice? Visits);

    public static IServiceCollection AddCoverageFeature(this IServiceCollection services)
    {
        services.TryAddScoped<RepStore>();
        services.AddScoped<CoverageStore>();
        services.AddScoped<TownMoveStore>();
        services.AddScoped<TransferStore>();
        services.AddScoped<BatchStore>();
        services.AddScoped<BatchReversalStore>();
        services.AddScoped<SpecialistStore>();
        services.AddScoped<ManagedAreaStore>();
        services.AddScoped<UnassignedLocationStore>();
        services.AddScoped<RepCoverageStore>();
        return services;
    }

    public static void MapCoverageEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder territories = manager.MapGroup("/territories");
        territories.MapGet("/", ListAsync);
        territories.MapGet("/towns/{townId:int}/locations", ListLocationsAsync);
        territories.MapGet("/locations/{locationId:int}/coverage", FindLocationCoverageAsync);
        territories.MapGet("/{level}/{id:int}/assignment", FindAssignmentAsync);
        territories.MapPut("/{level}/{id:int}/assignment", AssignAsync);
    }

    private static async Task<IResult> ListAsync(
        int? regionId, int? countyId, string? after, CoverageStore store, CancellationToken cancellationToken)
    {
        if (after?.Length > GeographyLevel.MaxNameLength || GeographyLevel.Under(regionId, countyId) is null)
            return Results.BadRequest();

        return await store.ListAsync(regionId, countyId, after, cancellationToken) is { } page
            ? Results.Ok(page)
            : Results.NotFound();
    }

    private static async Task<IResult> ListLocationsAsync(
        int townId, int? after, CoverageStore store, CancellationToken cancellationToken) =>
        await store.ListLocationsAsync(townId, after, cancellationToken) is { } page
            ? Results.Ok(page)
            : Results.NotFound();

    private static async Task<IResult> FindLocationCoverageAsync(
        int locationId,
        CoverageStore store,
        SpecialistStore specialists,
        LocationSetupStore setups,
        VisitDueStore visitDues,
        CancellationToken cancellationToken)
    {
        if (await store.FindLocationCoverageAsync(locationId, cancellationToken) is not { } coverage)
            return Results.NotFound();

        // Managers read the times as they were in Ireland.
        return Results.Ok(new
        {
            coverage.Path,
            Visits = await setups.ReadVisitsAsync(locationId, cancellationToken),
            VisitsDue = await visitDues.ListAsync(locationId, cancellationToken),
            Specialists = await specialists.ListAtAsync(locationId, cancellationToken),
            Assignments = coverage.History.Assignments.Select(period => period with
            {
                From = BusinessCalendar.ToLocal(period.From),
                Until = period.Until is { } until ? BusinessCalendar.ToLocal(until) : null
            }),
            TownMoves = coverage.History.TownMoves.Select(move => move with { At = BusinessCalendar.ToLocal(move.At) })
        });
    }

    private static async Task<IResult> FindAssignmentAsync(
        string level,
        int id,
        string? repId,
        HttpContext context,
        StaffRoleClient staff,
        CoverageStore store,
        CancellationToken cancellationToken)
    {
        if (ReadPlace(level, id) is not { } place || await store.FindAsync(place, cancellationToken) is not { } path)
            return Results.NotFound();
        if (await StaffAuthorization.ReadRepsAsync(context, staff) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (string.IsNullOrEmpty(repId))
            return Results.Ok(new AssignmentForm(path, reps, null, null));

        // Someone who is no longer a rep is left out of the answer, so the caller has to choose again.
        StaffMember? rep = FindRep(reps, repId);
        AssignmentImpact? impact = rep is null ? null : await store.PreviewAsync(place, rep.Id, cancellationToken);
        if (impact is not null && impact.Moving.Any(move => move.RepId is not null))
            impact = impact with { Visits = await store.ReadMovingVisitsAsync(place, cancellationToken) };
        return Results.Ok(new AssignmentForm(path, reps, rep, impact));
    }

    private static async Task<IResult> AssignAsync(
        string level,
        int id,
        AssignRep request,
        HttpContext context,
        StaffRoleClient staff,
        CoverageStore store,
        CancellationToken cancellationToken)
    {
        if (ReadPlace(level, id) is not { } place)
            return Results.NotFound();
        if (request.Moving is null)
            return Results.BadRequest();
        if (await StaffAuthorization.ReadRepsAsync(context, staff) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (FindRep(reps, request.RepId) is not { } rep)
            return ValidationProblems.SingleField(nameof(request.RepId), "Choose a current rep.");
        if (request.Visits is { LeavesAny: true } &&
            Array.Exists(request.Moving, move => move.RepId is not null && FindRep(reps, move.RepId) is null))
            return ValidationProblems.SingleField(nameof(request.Visits), TransferEndpoints.NotARepText);

        AssignStatus status = await store.AssignAsync(
            place, rep, context.User.FindFirstValue("sub")!, request.Moving, request.Visits, cancellationToken);
        return status switch
        {
            AssignStatus.PlaceNotFound => Results.NotFound(),
            AssignStatus.ImpactChanged => Results.Conflict(),
            AssignStatus.Assigned => Results.Ok(new AssignedPlace((await store.FindAsync(place, cancellationToken))!, rep)),
            _ => throw new UnreachableException($"Unexpected {nameof(AssignStatus)}: {status}.")
        };
    }

    // Read here, because route values are matched to an enum with regard to case.
    private static PlaceKey? ReadPlace(string level, int id) =>
        Enum.TryParse(level, ignoreCase: true, out CoverageLevel parsed) && Enum.IsDefined(parsed)
            ? new PlaceKey(parsed, id)
            : null;

    private static StaffMember? FindRep(IReadOnlyList<StaffMember> reps, string? repId) =>
        reps.FirstOrDefault(rep => string.Equals(rep.Id, repId, StringComparison.Ordinal));
}

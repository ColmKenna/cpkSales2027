using System.Security.Claims;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints that a Sales Manager uses to set how often and for how long a location is visited.</summary>
internal static class VisitPlanEndpoints
{
    /// <param name="Replaces">What was set for the location when the caller read it.</param>
    private sealed record ReplacePlan(int? EveryWeeks, int? Minutes, DateOnly? CycleStart, VisitPlan? Replaces);

    public static void MapVisitPlanEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder visits = manager.MapGroup("/territories/locations/{locationId:int}/visits");
        visits.MapGet("/", FindAsync);
        visits.MapPut("/", SetAsync);
    }

    private static async Task<IResult> FindAsync(
        int locationId, VisitPlanStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(locationId, cancellationToken) is { } details
            ? Results.Ok(details)
            : Results.NotFound();

    /// <summary>Answers 409 when something else is set for the location than the caller saw.</summary>
    private static async Task<IResult> SetAsync(
        int locationId,
        ReplacePlan request,
        ClaimsPrincipal user,
        VisitPlanStore store,
        CancellationToken cancellationToken)
    {
        if (request.Replaces is null)
            return Refuse(nameof(request.Replaces), "Send the plan that this one replaces.");
        if (LocationProfileEndpoints.CheckVisits(request.EveryWeeks, request.Minutes) is { } problem)
            return problem;

        var plan = new VisitPlan(request.EveryWeeks, request.Minutes, request.CycleStart);
        SetVisitPlanResult result = await store.SetAsync(
            locationId, plan, request.Replaces, user.FindFirstValue("sub")!, cancellationToken);
        return result.Status switch
        {
            SetVisitPlanStatus.Saved => Results.Ok(plan),
            SetVisitPlanStatus.LocationNotFound => Results.NotFound(),
            SetVisitPlanStatus.CycleStartNotAllowed => Refuse(nameof(request.CycleStart), result.Problem!),
            _ => Results.Conflict()
        };
    }

    private static IResult Refuse(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

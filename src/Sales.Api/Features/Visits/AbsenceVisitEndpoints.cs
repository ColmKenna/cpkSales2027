using System.Security.Claims;
using Sales.Api.Auth;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints that a Sales Manager uses to decide what happens to the visits that an absence affects.</summary>
internal static class AbsenceVisitEndpoints
{
    /// <summary>More visits than a rep has open, so a request with more is a mistake.</summary>
    private const int MaxVisits = 5000;

    private sealed record CoveringRep(string Id, string Name, string? Email);

    /// <param name="Reps">Who can cover: every current rep but the one who is off.</param>
    private sealed record AbsenceVisitPage(AbsenceDecisions Absence, IEnumerable<CoveringRep> Reps);

    /// <param name="Seen">The days off that the caller saw.</param>
    /// <param name="ExtendTo">Null to give each visit the deadline that is suggested for it.</param>
    private sealed record DecideVisits(
        AbsentDays? Seen,
        int[]? VisitIds,
        AbsenceDecision? Decision,
        DateOnly? ExtendTo,
        string? CoveringRepId,
        bool OnlyUndecided);

    private sealed record DecidedVisits(int Count, int Skipped);

    public static void MapAbsenceVisitEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder visits = manager.MapGroup("/absences/{id:int}/visits");
        visits.MapGet("/", FindAsync);
        visits.MapPut("/", DecideAsync);
    }

    private static async Task<IResult> FindAsync(
        int id,
        HttpContext context,
        StaffRoleClient client,
        AbsenceVisitStore store,
        CancellationToken cancellationToken)
    {
        if (await store.FindAsync(id, cancellationToken) is not { } absence)
            return Results.NotFound();
        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        return Results.Ok(new AbsenceVisitPage(
            absence,
            reps.Where(rep => rep.Id != absence.RepId).Select(rep => new CoveringRep(rep.Id, rep.Name, rep.Email))));
    }

    /// <summary>Answers 409 when the absence is not the one that the caller saw any more.</summary>
    private static async Task<IResult> DecideAsync(
        int id,
        DecideVisits request,
        ClaimsPrincipal user,
        HttpContext context,
        StaffRoleClient client,
        AbsenceVisitStore store,
        CancellationToken cancellationToken)
    {
        if (request is not { Seen: { } seen, VisitIds: { Length: > 0 and <= MaxVisits } visitIds, Decision: { } decision } ||
            !Enum.IsDefined(decision))
            return Refuse("Choose the visits and what happens to them.");

        StaffMember? coveringRep = null;
        if (decision == AbsenceDecision.Cover)
        {
            if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            coveringRep = reps.SingleOrDefault(
                rep => string.Equals(rep.Id, request.CoveringRepId, StringComparison.Ordinal));
        }

        DecideVisitsResult result = await store.DecideAsync(
            id,
            seen,
            visitIds,
            new VisitDecision(decision, request.ExtendTo, coveringRep),
            request.OnlyUndecided,
            user.FindFirstValue("sub")!,
            cancellationToken);
        return result.Status switch
        {
            DecideVisitsStatus.Decided => Results.Ok(new DecidedVisits(result.Count, result.Skipped)),
            DecideVisitsStatus.NotAllowed => Refuse(result.Problem!),
            _ => Results.Conflict()
        };
    }

    private static IResult Refuse(string problem) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(DecideVisits.Decision)] = [problem] });
}

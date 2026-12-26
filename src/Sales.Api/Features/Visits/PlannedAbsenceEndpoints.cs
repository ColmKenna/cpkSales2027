using System.Security.Claims;
using Sales.Api.Auth;
using Sales.Api.Features.Coverage;

namespace Sales.Api.Features.Visits;

/// <summary>
///     The endpoints that a Sales Manager uses to record when reps are off. The identity server says who the current reps
///     are.
/// </summary>
internal static class PlannedAbsenceEndpoints
{
    /// <param name="WorkingDayMinutes">How long the rep works on a day, which part of a day off is less than.</param>
    private sealed record AbsenceRep(string Id, string Name, string? Email, int WorkingDayMinutes);

    /// <param name="Today">The day in Ireland that this was read on.</param>
    private sealed record AbsencePage(
        DateOnly Today, IEnumerable<AbsenceRep> Reps, IReadOnlyList<RepAbsence> Absences);

    /// <param name="MinutesOff">For part of one day. Null for whole days.</param>
    /// <param name="Extended">What the caller agreed to extend the overlapping absences to, or null.</param>
    private sealed record RecordAbsence(
        string? RepId, DateOnly? StartsOn, DateOnly? EndsOn, int? MinutesOff, AbsentDays? Extended);

    /// <param name="Days">What is recorded now, or null when nothing was saved because an absence overlaps.</param>
    private sealed record RecordedAbsence(
        string RepName,
        AbsentDays? Days,
        int VisitsOffTheirDay,
        IReadOnlyList<AbsentDays> Existing,
        AbsentDays? Extended);

    /// <param name="IsRemoved">Whether nothing is left of it, because it had not begun before today.</param>
    private sealed record EndedAbsence(int Id, bool IsRemoved);

    public static void MapPlannedAbsenceEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder absences = manager.MapGroup("/absences");
        absences.MapGet("/", ListAsync);
        absences.MapPost("/", RecordAsync);
        absences.MapDelete("/{id:int}", EndAsync);
    }

    private static async Task<IResult> ListAsync(
        HttpContext context,
        StaffRoleClient client,
        PlannedAbsenceStore store,
        RepWorkingDayStore workingDays,
        CancellationToken cancellationToken)
    {
        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        IReadOnlyDictionary<string, WorkingDay> own = await workingDays.ListAsync(cancellationToken);
        return Results.Ok(new AbsencePage(
            store.Today,
            reps.Select(rep => new AbsenceRep(
                rep.Id, rep.Name, rep.Email, own.GetValueOrDefault(rep.Id, WorkingDay.Usual).Minutes)),
            await store.ListAsync(cancellationToken)));
    }

    private static async Task<IResult> RecordAsync(
        RecordAbsence request,
        ClaimsPrincipal user,
        HttpContext context,
        StaffRoleClient client,
        PlannedAbsenceStore store,
        CancellationToken cancellationToken)
    {
        if (request is not { StartsOn: { } startsOn, EndsOn: { } endsOn })
            return Refuse("Give the first and the last day off.");
        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (reps.SingleOrDefault(member => string.Equals(member.Id, request.RepId, StringComparison.Ordinal)) is not { } rep)
            return Results.NotFound();

        RecordAbsenceResult result = await store.RecordAsync(
            rep,
            new AbsentDays(startsOn, endsOn, request.MinutesOff),
            request.Extended,
            user.FindFirstValue("sub")!,
            cancellationToken);
        return result.Status == RecordAbsenceStatus.NotAllowed
            ? Refuse(result.Problem!)
            : Results.Ok(new RecordedAbsence(
                rep.Name, result.Days, result.VisitsOffTheirDay, result.Existing ?? [], result.Extended));
    }

    /// <summary>Answers 409 when the absence is not the one that the caller saw any more.</summary>
    private static async Task<IResult> EndAsync(
        int id,
        DateOnly startsOn,
        DateOnly endsOn,
        int? minutesOff,
        ClaimsPrincipal user,
        PlannedAbsenceStore store,
        CancellationToken cancellationToken)
    {
        EndAbsenceStatus status = await store.EndAsync(
            id, new AbsentDays(startsOn, endsOn, minutesOff), user.FindFirstValue("sub")!, cancellationToken);
        return status == EndAbsenceStatus.AbsenceChanged
            ? Results.Conflict()
            : Results.Ok(new EndedAbsence(id, status == EndAbsenceStatus.Removed));
    }

    private static IResult Refuse(string problem) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(RecordAbsence.EndsOn)] = [problem] });
}

using Sales.Api.Auth;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     The endpoints a Sales Manager uses to say how long each rep's Working Day is, and how much travel to allow for
///     each visit. The identity server says who the current reps are.
/// </summary>
internal static class RepWorkingDayEndpoints
{
    private sealed record RepWorkingDay(string Id, string Name, string? Email, int Minutes, int TravelMinutes);

    private sealed record SetWorkingDay(int? Minutes, int? TravelMinutes);

    public static IServiceCollection AddRepWorkingDayFeature(this IServiceCollection services) =>
        services.AddScoped<RepWorkingDayStore>();

    public static void MapRepWorkingDayEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder workingDays = manager.MapGroup("/working-days");
        workingDays.MapGet("/", ListAsync);
        workingDays.MapPut("/{repId}", SetAsync);
    }

    private static async Task<IResult> ListAsync(
        HttpContext context, StaffRoleClient client, RepWorkingDayStore store, CancellationToken cancellationToken)
    {
        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        IReadOnlyDictionary<string, WorkingDay> workingDays = await store.ListAsync(cancellationToken);
        return Results.Ok(reps.Select(rep => Describe(rep, workingDays.GetValueOrDefault(rep.Id, WorkingDay.Usual))));
    }

    private static async Task<IResult> SetAsync(
        string repId,
        SetWorkingDay request,
        HttpContext context,
        StaffRoleClient client,
        RepWorkingDayStore store,
        CancellationToken cancellationToken)
    {
        if (request.Minutes is not { } minutes || !WorkingDayRules.IsWorkingDay(minutes))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(SetWorkingDay.Minutes)] =
                    [$"Enter 1 to {WorkingDayRules.MaxHours} hours, in quarters of an hour."]
            });
        if (request.TravelMinutes is not { } travelMinutes || !WorkingDayRules.IsTravel(travelMinutes))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(SetWorkingDay.TravelMinutes)] =
                    [$"Enter a whole number of minutes from 0 to {WorkingDayRules.MaxTravelMinutes}."]
            });
        if (await StaffAuthorization.ReadRepsAsync(context, client) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (reps.SingleOrDefault(member => string.Equals(member.Id, repId, StringComparison.Ordinal)) is not { } rep)
            return Results.NotFound();

        var workingDay = new WorkingDay(minutes, travelMinutes);
        await store.SetAsync(rep, workingDay, cancellationToken);
        return Results.Ok(Describe(rep, workingDay));
    }

    private static RepWorkingDay Describe(StaffMember rep, WorkingDay workingDay) =>
        new(rep.Id, rep.Name, rep.Email, workingDay.Minutes, workingDay.TravelMinutes);
}

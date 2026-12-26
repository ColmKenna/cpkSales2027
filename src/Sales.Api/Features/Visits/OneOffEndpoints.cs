using System.Security.Claims;
using Sales.Api.Auth;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints a Sales Manager uses to ask for a one-off visit at a location, and to cancel it.</summary>
internal static class OneOffEndpoints
{
    private sealed record Form(IReadOnlyList<StaffMember> Reps, OneOffForm Details);

    /// <param name="Key">New for each visit. Sending the same one again creates nothing.</param>
    /// <param name="RepId">Who makes the visit.</param>
    /// <param name="SeenOwnerId">The Primary Rep that the manager saw, or null when there was none.</param>
    private sealed record NewOneOff(
        Guid Key,
        string? RepId,
        string? SeenOwnerId,
        DateOnly? StartsOn,
        DateOnly? EndsOn,
        string? Reason,
        int? ReasonTypeId,
        DateOnly? SuggestedOn,
        int? Minutes);

    private sealed record SavedOneOff(int Id);

    public static void MapOneOffEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder visits = manager.MapGroup("/territories/locations/{locationId:int}/one-offs");
        visits.MapGet("/new", ReadFormAsync);
        visits.MapPost("/", CreateAsync);
        visits.MapDelete("/{visitId:int}", CancelAsync);
    }

    private static async Task<IResult> ReadFormAsync(
        int locationId,
        HttpContext context,
        StaffRoleClient staff,
        OneOffStore store,
        CancellationToken cancellationToken)
    {
        if (await store.ReadFormAsync(locationId, cancellationToken) is not { } form)
            return Results.NotFound();
        return await StaffAuthorization.ReadRepsAsync(context, staff) is { } reps
            ? Results.Ok(new Form(reps, form))
            : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>Answers 409 when the location was closed or got another Primary Rep since the caller read it.</summary>
    private static async Task<IResult> CreateAsync(
        int locationId,
        NewOneOff request,
        HttpContext context,
        StaffRoleClient staff,
        BusinessCalendar calendar,
        OneOffStore store,
        CancellationToken cancellationToken)
    {
        if (request.Key == Guid.Empty)
            return Results.BadRequest();

        string? reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        if (CampaignRules.FindWindowProblem(request.StartsOn, request.EndsOn, calendar.Today) is { } windowProblem)
            return Refuse(nameof(request.EndsOn), windowProblem);
        if (reason?.Length > CampaignRules.MaxReasonLength)
            return Refuse(nameof(request.Reason), $"Use at most {CampaignRules.MaxReasonLength} characters.");
        if (request.SuggestedOn is { } day && OneOffRules.FindSuggestedDayProblem(
                day, request.StartsOn!.Value, request.EndsOn!.Value) is { } dayProblem)
            return Refuse(nameof(request.SuggestedOn), dayProblem);
        if (LocationProfileEndpoints.CheckVisits(everyWeeks: null, request.Minutes) is { } minutesProblem)
            return minutesProblem;

        if (await StaffAuthorization.ReadRepsAsync(context, staff) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (reps.FirstOrDefault(member => member.Id == request.RepId) is not { } rep)
            return Refuse(nameof(request.RepId), "Choose a current rep.");

        CreateOneOffResult result = await store.CreateAsync(
            locationId,
            new OneOffEntry(
                request.Key,
                rep,
                request.SeenOwnerId,
                request.StartsOn!.Value,
                request.EndsOn!.Value,
                reason,
                request.ReasonTypeId,
                request.SuggestedOn,
                request.Minutes),
            context.User.FindFirstValue("sub")!,
            cancellationToken);
        return result.Status switch
        {
            CreateOneOffStatus.Created => Results.Ok(new SavedOneOff(result.Id!.Value)),
            CreateOneOffStatus.LocationNotFound => Results.NotFound(),
            CreateOneOffStatus.UnknownReasonType => Refuse(nameof(request.ReasonTypeId), "Choose a type from the list."),
            _ => Results.Conflict()
        };
    }

    /// <summary>Answers 409 when the visit is not open any more.</summary>
    private static async Task<IResult> CancelAsync(
        int locationId,
        int visitId,
        ClaimsPrincipal user,
        OneOffStore store,
        CancellationToken cancellationToken) =>
        await store.CancelAsync(locationId, visitId, user.FindFirstValue("sub")!, cancellationToken) switch
        {
            CancelOneOffStatus.Cancelled => Results.Ok(new SavedOneOff(visitId)),
            CancelOneOffStatus.NotFound => Results.NotFound(),
            _ => Results.Conflict()
        };

    private static IResult Refuse(string field, string problem) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [problem] });
}

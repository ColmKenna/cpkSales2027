using System.Security.Claims;
using Sales.Api.Auth;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints a Sales Manager uses to create Visit Campaigns, and to follow and change them.</summary>
internal static class CampaignEndpoints
{
    private sealed record CampaignForm(IReadOnlyList<StaffMember> Reps, ScopeChoices Scope, CampaignChoices Choices);

    private sealed record NewOutcome(string? Name, bool CompletesVisit);

    private sealed record NewVisit(int LocationId, string? RepId, bool AssignsLocation);

    /// <param name="Key">New for each campaign. Sending the same one again creates nothing.</param>
    private sealed record NewCampaign(
        Guid Key,
        string? Name,
        DateOnly? StartsOn,
        DateOnly? EndsOn,
        string? Reason,
        int? ReasonTypeId,
        NewOutcome[]? Outcomes,
        int? BrandId,
        NewVisit[]? Visits);

    private sealed record SavedCampaign(int Id);

    /// <param name="Seen">The deadline that the manager saw.</param>
    private sealed record NewDeadline(DateOnly? Seen, DateOnly? EndsOn);

    private sealed record ExtendedVisits(int Count);

    private sealed record VisitsToCancel(int[]? VisitIds);

    public static void MapCampaignEndpoints(this RouteGroupBuilder manager)
    {
        RouteGroupBuilder campaigns = manager.MapGroup("/campaigns");
        campaigns.MapGet("/", async (int? after, CampaignStore store, CancellationToken cancellationToken) =>
            Results.Ok(await store.ListAsync(after, cancellationToken)));
        campaigns.MapGet("/{id:int}", async (int id, CampaignStore store, CancellationToken cancellationToken) =>
            await store.FindAsync(id, cancellationToken) is { } details ? Results.Ok(details) : Results.NotFound());
        campaigns.MapGet("/new", FindLocationsAsync);
        campaigns.MapPost("/", CreateAsync);
        campaigns.MapPut("/{id:int}/deadline", ExtendAsync);
        campaigns.MapPost("/{id:int}/cancelled-visits", CancelAsync);
    }

    /// <summary>Answers 409 when the campaign is not as the manager saw it any more.</summary>
    private static async Task<IResult> ExtendAsync(
        int id, NewDeadline request, CampaignChangeStore store, CancellationToken cancellationToken)
    {
        if (request.Seen is not { } seen)
            return Results.BadRequest();
        if (request.EndsOn is not { } endsOn)
            return ValidationProblems.SingleField(nameof(request.EndsOn), "Enter the new due date.");

        ExtendCampaignResult result = await store.ExtendAsync(id, seen, endsOn, cancellationToken);
        return result.Status switch
        {
            ExtendCampaignStatus.Extended => Results.Ok(new ExtendedVisits(result.Count)),
            ExtendCampaignStatus.NotFound => Results.NotFound(),
            ExtendCampaignStatus.NotAllowed => ValidationProblems.SingleField(nameof(request.EndsOn), result.Problem!),
            _ => Results.Conflict()
        };
    }

    private static async Task<IResult> CancelAsync(
        int id,
        VisitsToCancel request,
        HttpContext context,
        CampaignChangeStore store,
        CancellationToken cancellationToken) =>
        request.VisitIds is not { Length: > 0 and <= CampaignRules.MaxLocations } visitIds
            ? Results.BadRequest()
            : await store.CancelAsync(id, visitIds, context.User.FindFirstValue("sub")!, cancellationToken) is { } cancelled
                ? Results.Ok(cancelled)
                : Results.NotFound();

    private static async Task<IResult> FindLocationsAsync(
        [AsParameters] CampaignFilter filter,
        HttpContext context,
        StaffRoleClient staff,
        SpecialistStore specialists,
        CampaignStore store,
        CancellationToken cancellationToken)
    {
        if (filter.Search?.Length > CustomerDirectory.MaxNameLength)
            return Results.BadRequest();
        if (await StaffAuthorization.ReadRepsAsync(context, staff) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        return Results.Ok(new CampaignForm(
            reps,
            await specialists.ReadChoicesAsync(cancellationToken),
            await store.FindLocationsAsync(
                context.User.FindFirstValue("sub")!, filter, IdsOf(reps), cancellationToken)));
    }

    /// <summary>Answers 409 when the locations or their reps are not as the manager saw them any more.</summary>
    private static async Task<IResult> CreateAsync(
        NewCampaign request,
        HttpContext context,
        StaffRoleClient staff,
        BusinessCalendar calendar,
        CampaignStore store,
        CancellationToken cancellationToken)
    {
        if (NameRules.Validate(request.Name, CampaignRules.MaxNameLength, out string name) is { } nameProblem)
            return nameProblem;

        string? reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        NewOutcome[] outcomes = request.Outcomes ?? [];
        if (request.Key == Guid.Empty || outcomes.Contains(null) ||
            request.Visits is not { Length: > 0 and <= CampaignRules.MaxLocations } visits || visits.Contains(null) ||
            visits.DistinctBy(visit => visit.LocationId).Count() < visits.Length)
            return Results.BadRequest();
        if (CampaignRules.FindWindowProblem(request.StartsOn, request.EndsOn, calendar.Today) is { } windowProblem)
            return ValidationProblems.SingleField(nameof(request.EndsOn), windowProblem);
        if (reason?.Length > CampaignRules.MaxReasonLength)
            return ValidationProblems.SingleField(
                nameof(request.Reason), $"Use at most {CampaignRules.MaxReasonLength} characters.");
        if (CampaignRules.FindOutcomesProblem([.. outcomes.Select(o => (o.Name, o.CompletesVisit))]) is { } outcomeProblem)
            return ValidationProblems.SingleField(nameof(request.Outcomes), outcomeProblem);

        if (await StaffAuthorization.ReadRepsAsync(context, staff) is not { } reps)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        // An owner who is no longer a rep keeps their locations until somebody gets those, and the visits with them.
        Dictionary<string, StaffMember> current = reps.ToDictionary(rep => rep.Id, StringComparer.Ordinal);
        if (visits.Any(visit => visit.RepId is null || (visit.AssignsLocation && !current.ContainsKey(visit.RepId))))
            return ValidationProblems.SingleField(nameof(request.Visits), "Choose a current rep for each Location.");

        CreateCampaignResult result = await store.CreateAsync(
            new CampaignEntry(
                request.Key,
                name,
                request.StartsOn!.Value,
                request.EndsOn!.Value,
                reason,
                request.ReasonTypeId,
                [.. outcomes.Select(outcome => (outcome.Name!.Trim(), outcome.CompletesVisit))],
                request.BrandId,
                [
                    .. visits.Select(visit => new CampaignVisitEntry(
                        visit.LocationId,
                        current.GetValueOrDefault(visit.RepId!) ?? new StaffMember(visit.RepId!, "", null),
                        visit.AssignsLocation))
                ]),
            IdsOf(reps),
            context.User.FindFirstValue("sub")!,
            cancellationToken);
        return result.Status switch
        {
            CreateCampaignStatus.Created => Results.Ok(new SavedCampaign(result.Id!.Value)),
            CreateCampaignStatus.UnknownReasonType =>
                ValidationProblems.SingleField(nameof(request.ReasonTypeId), "Choose a type from the list."),
            _ => Results.Conflict()
        };
    }

    private static HashSet<string> IdsOf(IReadOnlyList<StaffMember> reps) =>
        reps.Select(rep => rep.Id).ToHashSet(StringComparer.Ordinal);
}

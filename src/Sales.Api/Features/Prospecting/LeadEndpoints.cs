using System.Security.Claims;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

/// <summary>Prospecting service registration and the endpoints behind a rep's leads. The caller is always the rep.</summary>
internal static class LeadEndpoints
{
    /// <param name="SubmissionId">New for each lead. Sending the same one again saves nothing more.</param>
    private sealed record CaptureLead(Guid SubmissionId, string? Description, string? Source, DateOnly? ActionableFrom);

    private sealed record CloseLead(string? Reason);

    public static IServiceCollection AddProspectingFeature(this IServiceCollection services)
    {
        services.AddOptions<LeadOptions>()
            .BindConfiguration(LeadOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        return services.AddScoped<LeadStore>().AddScoped<ProspectStore>()
            .AddScoped<ProspectLocationStore>().AddScoped<DuplicateStore>();
    }

    public static void MapLeadEndpoints(this RouteGroupBuilder rep)
    {
        rep.MapGet("/leads", ListAsync);
        rep.MapPost("/leads", CaptureAsync);
        rep.MapPost("/leads/{id:int}/follow-up", FollowUpAsync);
        rep.MapPost("/leads/{id:int}/closure", CloseAsync);
    }

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal user, LeadStore store, CancellationToken cancellationToken) =>
        Results.Ok(await store.ListAsync(user.FindFirstValue("sub")!, cancellationToken));

    /// <summary>Answers 409 when the submission id was used for a lead that says something else.</summary>
    private static async Task<IResult> CaptureAsync(
        CaptureLead request,
        ClaimsPrincipal user,
        BusinessCalendar calendar,
        LeadStore store,
        CancellationToken cancellationToken)
    {
        if (request.SubmissionId == Guid.Empty)
            return Refuse(nameof(request.SubmissionId), "Give a submission id.");
        if (request.Description?.Trim() is not { Length: > 0 and <= LeadRules.MaxTextLength } description)
            return Refuse(nameof(request.Description), $"Say what and where it is in up to {LeadRules.MaxTextLength} characters.");
        if (request.Source?.Trim() is not { Length: > 0 and <= LeadRules.MaxTextLength } source)
            return Refuse(nameof(request.Source), $"Say where the lead came from in up to {LeadRules.MaxTextLength} characters.");
        if (request.ActionableFrom is { } day &&
            LeadRules.FindActionableFromProblem(day, calendar.Today) is { } dayProblem)
            return Refuse(nameof(request.ActionableFrom), dayProblem);

        return await store.CaptureAsync(
            user.FindFirstValue("sub")!,
            new LeadEntry(request.SubmissionId, description, source, request.ActionableFrom),
            cancellationToken) is { } saved
            ? Results.Ok(saved)
            : Results.Conflict();
    }

    /// <summary>Answers 409 when the lead is scheduled, dead or converted.</summary>
    private static async Task<IResult> FollowUpAsync(
        int id, ClaimsPrincipal user, LeadStore store, CancellationToken cancellationToken) =>
        Describe(await store.FollowUpAsync(user.FindFirstValue("sub")!, id, cancellationToken));

    /// <summary>Answers 409 when the lead was closed before with another reason, or converted.</summary>
    private static async Task<IResult> CloseAsync(
        int id, CloseLead request, ClaimsPrincipal user, LeadStore store, CancellationToken cancellationToken) =>
        request.Reason?.Trim() is { Length: > 0 and <= LeadRules.MaxTextLength } reason
            ? Describe(await store.CloseAsync(user.FindFirstValue("sub")!, id, reason, cancellationToken))
            : Refuse(nameof(request.Reason), $"Say why you close it in up to {LeadRules.MaxTextLength} characters.");

    private static IResult Describe(LeadChange change) => change switch
    {
        { Lead: null } => Results.NotFound(),
        { IsSaved: false } => Results.Conflict(),
        _ => Results.Ok(change.Lead)
    };

    private static IResult Refuse(string field, string problem) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [problem] });
}

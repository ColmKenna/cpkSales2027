using System.Security.Claims;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

/// <summary>Prospecting service registration and the endpoints behind a rep's leads. The caller is always the rep.</summary>
internal static class LeadEndpoints
{
    /// <param name="SubmissionId">New for each lead. Sending the same one again saves nothing more.</param>
    private sealed record CaptureLead(Guid SubmissionId, string? Description, string? Source, DateOnly? ActionableFrom);

    public static IServiceCollection AddProspectingFeature(this IServiceCollection services) =>
        services.AddScoped<LeadStore>();

    public static void MapLeadEndpoints(this RouteGroupBuilder rep)
    {
        rep.MapGet("/leads", ListAsync);
        rep.MapPost("/leads", CaptureAsync);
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

    private static IResult Refuse(string field, string problem) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [problem] });
}

using System.Security.Claims;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

/// <summary>Prospecting service registration and the endpoints behind a rep's leads. The caller is always the rep.</summary>
internal static class LeadEndpoints
{
    /// <param name="SubmissionId">New for each lead. Sending the same one again saves nothing more.</param>
    /// <param name="Captured">Set when the rep captured it on a tablet and sends it now.</param>
    private sealed record CaptureLead(
        Guid SubmissionId, string? Description, string? Source, DateOnly? ActionableFrom, OfflineCapture? Captured);

    private sealed record CloseLead(string? Reason);

    /// <param name="ClosedReason">Why the rep closed it, or null when they followed it up.</param>
    private sealed record UpdateLead(Guid LeadSubmissionId, string? ClosedReason, OfflineCapture? Captured);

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
        rep.MapPost("/lead-updates", UpdateAsync);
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
            return ValidationProblems.SingleField(nameof(request.SubmissionId), "Give a submission id.");
        if (request.Description?.Trim() is not { Length: > 0 and <= LeadRules.MaxTextLength } description)
            return ValidationProblems.SingleField(
                nameof(request.Description), $"Say what and where it is in up to {LeadRules.MaxTextLength} characters.");
        if (request.Source?.Trim() is not { Length: > 0 and <= LeadRules.MaxTextLength } source)
            return ValidationProblems.SingleField(
                nameof(request.Source), $"Say where the lead came from in up to {LeadRules.MaxTextLength} characters.");

        // On a tablet, the rep chose from the days that its own clock allowed, however long ago that was.
        DateOnly today = request.Captured is { } capture ? DateOnly.FromDateTime(capture.At.DateTime) : calendar.Today;
        if (request.ActionableFrom is { } day && LeadRules.FindActionableFromProblem(day, today) is { } dayProblem)
            return ValidationProblems.SingleField(nameof(request.ActionableFrom), dayProblem);

        string repId = user.FindFirstValue("sub")!;
        var entry = new LeadEntry(request.SubmissionId, description, source, request.ActionableFrom);
        if (request.Captured is { } captured)
            return await store.CaptureOfflineAsync(repId, entry, captured, cancellationToken) switch
            {
                { Status: CaptureLeadStatus.NotInSnapshot } =>
                    ValidationProblems.SingleField(nameof(request.Captured), "Name a snapshot of yours."),
                { LeadId: { } id } => Results.Ok(new SavedCapture(id, [])),
                _ => Results.Conflict()
            };

        return await store.CaptureAsync(repId, entry, cancellationToken) is { } saved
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
            : ValidationProblems.SingleField(
                nameof(request.Reason), $"Say why you close it in up to {LeadRules.MaxTextLength} characters.");

    /// <summary>Takes what a rep did with a lead on a tablet, whatever happened to the lead since.</summary>
    private static async Task<IResult> UpdateAsync(
        UpdateLead request, ClaimsPrincipal user, LeadStore store, CancellationToken cancellationToken)
    {
        if (request.Captured is not { } captured)
            return ValidationProblems.SingleField(
                nameof(request.Captured), "Say when the lead was changed, and with which snapshot.");
        string? reason = request.ClosedReason?.Trim();
        if (reason is { Length: 0 or > LeadRules.MaxTextLength })
            return ValidationProblems.SingleField(
                nameof(request.ClosedReason), $"Say why you close it in up to {LeadRules.MaxTextLength} characters.");

        return await store.UpdateOfflineAsync(
            user.FindFirstValue("sub")!, new LeadUpdate(request.LeadSubmissionId, reason, captured), cancellationToken) switch
        {
            { Saved: { } saved } => Results.Ok(saved),
            { Status: UpdateLeadStatus.NotFound } => Results.NotFound(),
            _ => ValidationProblems.SingleField(nameof(request.Captured), "Name a snapshot of yours.")
        };
    }

    private static IResult Describe(LeadChange change) => change switch
    {
        { Lead: null } => Results.NotFound(),
        { IsSaved: false } => Results.Conflict(),
        _ => Results.Ok(change.Lead)
    };
}

using System.Security.Claims;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Prospecting;

/// <summary>The endpoints a rep uses to turn a lead into a prospect. The caller is always the rep.</summary>
internal static class ProspectEndpoints
{
    /// <param name="SubmissionId">New for each prospect. Sending the same one again saves nothing more.</param>
    private sealed record CreateProspect(Guid SubmissionId, int LeadId, string? Name, int TownId, string? Notes);

    public static void MapProspectEndpoints(this RouteGroupBuilder rep)
    {
        rep.MapGet("/leads/{id:int}/prospect", StartAsync);
        rep.MapPost("/prospects", CreateAsync);
        rep.MapGet("/towns", FindTownsAsync);
    }

    private static async Task<IResult> StartAsync(
        int id, ClaimsPrincipal user, ProspectStore store, CancellationToken cancellationToken) =>
        await store.StartAsync(user.FindFirstValue("sub")!, id, cancellationToken) is { } start
            ? Results.Ok(start)
            : Results.NotFound();

    /// <summary>A rep can visit a business anywhere, so these are not only the towns that they cover.</summary>
    private static async Task<IResult> FindTownsAsync(
        string? startsWith, GeographyStore store, CancellationToken cancellationToken) =>
        NameRules.Validate(startsWith, GeographyLevel.MaxNameLength, out string prefix) ??
        Results.Ok(await store.FindTownsAsync(prefix, cancellationToken));

    /// <summary>
    ///     Answers 409 when the lead is scheduled, dead or converted, or when the submission id was used for a prospect
    ///     that says something else.
    /// </summary>
    private static async Task<IResult> CreateAsync(
        CreateProspect request, ClaimsPrincipal user, ProspectStore store, CancellationToken cancellationToken)
    {
        if (request.SubmissionId == Guid.Empty)
            return Refuse(nameof(request.SubmissionId), "Give a submission id.");
        if (NameRules.Validate(request.Name, CustomerDirectory.MaxNameLength, out string name) is { } problem)
            return problem;
        string? notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        if (notes?.Length > ProspectRules.MaxNotesLength)
            return Refuse(nameof(request.Notes), $"Use at most {ProspectRules.MaxNotesLength} characters.");

        CreateProspectResult result = await store.CreateAsync(
            user.FindFirstValue("sub")!,
            new ProspectEntry(request.SubmissionId, request.LeadId, name, request.TownId, notes),
            cancellationToken);
        return result.Status switch
        {
            CreateProspectStatus.LeadNotFound => Results.NotFound(),
            CreateProspectStatus.TownNotFound => Refuse(nameof(request.TownId), "Choose a town."),
            CreateProspectStatus.Refused => Results.Conflict(),
            _ => Results.Ok(result.Prospect)
        };
    }

    private static IResult Refuse(string field, string problem) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [problem] });
}

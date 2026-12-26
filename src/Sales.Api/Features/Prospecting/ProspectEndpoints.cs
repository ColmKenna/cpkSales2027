using System.Security.Claims;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

/// <summary>The endpoints a rep uses to save a prospect, from a lead or without one, and to list their own. The caller is always the rep.</summary>
internal static class ProspectEndpoints
{
    /// <param name="SubmissionId">New for each prospect. Sending the same one again saves nothing more.</param>
    /// <param name="Sells">What it sells, in the shape of competitor notes.</param>
    private sealed record CreateProspect(
        Guid SubmissionId, int? LeadId, string? Name, int TownId, Susceptibility? Susceptibility,
        string? SusceptibilityNotes, CompetitorNoteRequest[]? Sells, string? Notes, ReadPosition? Position);

    private sealed record ReadPosition(double? Latitude, double? Longitude, double? AccuracyMetres);

    public static void MapProspectEndpoints(this RouteGroupBuilder rep)
    {
        rep.MapGet("/leads/{id:int}/prospect", StartAsync);
        rep.MapGet("/prospects", ListAsync);
        rep.MapPost("/prospects", CreateAsync);
        rep.MapGet("/towns", FindTownsAsync);
    }

    private static async Task<IResult> StartAsync(
        int id, ClaimsPrincipal user, ProspectStore store, CancellationToken cancellationToken) =>
        await store.StartAsync(user.FindFirstValue("sub")!, id, cancellationToken) is { } start
            ? Results.Ok(start)
            : Results.NotFound();

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal user, ProspectStore store, CancellationToken cancellationToken) =>
        Results.Ok(await store.ListAsync(user.FindFirstValue("sub")!, cancellationToken));

    /// <summary>A rep can visit a business anywhere, so these are not only the towns that they cover.</summary>
    private static async Task<IResult> FindTownsAsync(
        string? startsWith, GeographyStore store, CancellationToken cancellationToken) =>
        NameRules.Validate(startsWith, GeographyLevel.MaxNameLength, out string prefix) ??
        Results.Ok(await store.FindTownsAsync(prefix, cancellationToken));

    /// <summary>
    ///     Answers 409 when the lead is scheduled, dead or converted, or when the submission id was used for a prospect
    ///     that says something else. Answers 422 when the rep may not see a product or a category that it is linked to.
    /// </summary>
    private static async Task<IResult> CreateAsync(
        CreateProspect request, ClaimsPrincipal user, ProspectStore store, CancellationToken cancellationToken)
    {
        if (request.SubmissionId == Guid.Empty)
            return Refuse(nameof(request.SubmissionId), "Give a submission id.");
        if (NameRules.Validate(request.Name, CustomerDirectory.MaxNameLength, out string name) is { } problem)
            return problem;
        if (request.Susceptibility is not { } susceptibility || !Enum.IsDefined(susceptibility))
            return Refuse(nameof(request.Susceptibility), "Choose High, Medium or Low.");
        string? why = CompetitorNoteRequest.CleanText(request.SusceptibilityNotes);
        if (why?.Length > ProspectRules.MaxSusceptibilityNotesLength)
            return Refuse(
                nameof(request.SusceptibilityNotes),
                $"Use at most {ProspectRules.MaxSusceptibilityNotesLength} characters.");
        if (CompetitorNoteRequest.Read(request.Sells, out CompetitorNoteEntry[] sells) is { } noteProblem)
            return Refuse(nameof(request.Sells), noteProblem);
        string? notes = CompetitorNoteRequest.CleanText(request.Notes);
        if (notes?.Length > ProspectRules.MaxNotesLength)
            return Refuse(nameof(request.Notes), $"Use at most {ProspectRules.MaxNotesLength} characters.");
        PositionReading? position = null;
        if (request.Position is { } read)
        {
            if (read is not { Latitude: { } latitude, Longitude: { } longitude, AccuracyMetres: { } metres } ||
                !PositionRules.IsPosition(latitude, longitude) || !PositionRules.IsAccurate(metres))
                return Refuse(nameof(request.Position), "Give a position that a device read closely enough.");
            position = new PositionReading(new GeoPosition(latitude, longitude), metres);
        }

        CreateProspectResult result = await store.CreateAsync(
            user.FindFirstValue("sub")!,
            new ProspectEntry(
                request.SubmissionId, request.LeadId, name, request.TownId, susceptibility, why, notes)
            {
                Sells = sells, Position = position
            },
            cancellationToken);
        return result.Status switch
        {
            CreateProspectStatus.LeadNotFound => Results.NotFound(),
            CreateProspectStatus.TownNotFound => Refuse(nameof(request.TownId), "Choose a town."),
            CreateProspectStatus.ProductUnavailable => Results.UnprocessableEntity(),
            CreateProspectStatus.Refused => Results.Conflict(),
            _ => Results.Ok(result.Prospect)
        };
    }

    private static IResult Refuse(string field, string problem) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [problem] });
}

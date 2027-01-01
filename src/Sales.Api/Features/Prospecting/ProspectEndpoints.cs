using System.Diagnostics;
using System.Security.Claims;
using Sales.Api.Auth;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

/// <summary>The endpoints a rep uses to save a prospect, from a lead or without one, to complete it later and to list their own. The caller is always the rep.</summary>
internal static class ProspectEndpoints
{
    /// <param name="SubmissionId">New for each prospect. Sending the same one again saves nothing more.</param>
    /// <param name="Sells">What it sells, in the shape of competitor notes.</param>
    /// <param name="LeadSubmissionId">
    ///     The lead that a rep visited with a tablet, instead of its id, because the tablet can have captured it itself.
    /// </param>
    /// <param name="Captured">Set when the rep saved it on a tablet and sends it now.</param>
    private sealed record CreateProspect(
        Guid SubmissionId, int? LeadId, string? Name, int TownId, Susceptibility? Susceptibility,
        string? SusceptibilityNotes, CompetitorNoteRequest[]? Sells, string? Notes, ReadPosition? Position,
        Guid? LeadSubmissionId, OfflineCapture? Captured);

    /// <param name="Revision">The version of the details that the rep saw.</param>
    private sealed record CompleteProspect(int Revision, string? Address, string? MainContact, int? LocationTypeId);

    private sealed record RateProspect(Susceptibility? Susceptibility, string? Notes);

    /// <param name="Seen">The details that the tablet had when the rep changed them.</param>
    /// <param name="Chosen">The details after that.</param>
    /// <param name="Susceptibility">Null when the rep did not change it.</param>
    private sealed record UpdateProspect(
        Guid ProspectSubmissionId, ProspectDetails? Seen, ProspectDetails? Chosen, Susceptibility? Susceptibility,
        string? SusceptibilityNotes, OfflineCapture? Captured);

    private sealed record OpenedLocation(int LocationId);

    private sealed record ReadPosition(double? Latitude, double? Longitude, double? AccuracyMetres);

    public static void MapProspectEndpoints(this RouteGroupBuilder rep)
    {
        rep.MapGet("/leads/{id:int}/prospect", StartAsync);
        rep.MapGet("/prospects", ListAsync);
        rep.MapPost("/prospects", CreateAsync);
        rep.MapGet("/prospects/{id:int}", FindAsync);
        rep.MapPut("/prospects/{id:int}/details", CompleteAsync);
        rep.MapPut("/prospects/{id:int}/susceptibility", RateAsync);
        rep.MapPost("/prospects/{id:int}/location", OpenLocationAsync);
        rep.MapPost("/prospect-updates", UpdateAsync);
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

    private static async Task<IResult> FindAsync(
        int id, ClaimsPrincipal user, ProspectStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(user.FindFirstValue("sub")!, id, cancellationToken) is { } prospect
            ? Results.Ok(prospect)
            : Results.NotFound();

    /// <summary>
    ///     Answers 409 when the details were changed since the rep read them, Head Office closed the prospect, or it became a customer that has the detail already, and refuses a location type that can't be
    ///     chosen. A detail that is blank is still missing.
    /// </summary>
    private static async Task<IResult> CompleteAsync(
        int id,
        CompleteProspect request,
        HttpContext context,
        ProspectStore store,
        RepStore reps,
        CancellationToken cancellationToken)
    {
        ProspectDetails details = Clean(new ProspectDetails(request.Address, request.MainContact, request.LocationTypeId));
        if (FindProblem(details) is { } problem)
            return problem;

        // Head Office reads who the rep is, also when no manager ever chose them for anything.
        StaffMember rep = context.GetStaffMember();
        await reps.SaveAsync(rep, cancellationToken);
        CompleteProspectResult result = await store.CompleteAsync(
            rep.Id,
            id,
            request.Revision,
            details,
            cancellationToken);
        return result.Status switch
        {
            CompleteProspectStatus.NotFound => Results.NotFound(),
            CompleteProspectStatus.TypeNotAvailable => ValidationProblems.SingleField(
                nameof(request.LocationTypeId), "Choose another Location Type."),
            CompleteProspectStatus.DetailsChanged or CompleteProspectStatus.Closed => Results.Conflict(),
            CompleteProspectStatus.Saved => Results.Ok(result.Progress),
            _ => throw new UnreachableException($"Unexpected {nameof(CompleteProspectStatus)}: {result.Status}.")
        };
    }

    /// <summary>
    ///     Gives the prospect a location for calls and orders, or finds the one that it has. Answers 409 when Head Office
    ///     closed the prospect or the location is somebody else's now.
    /// </summary>
    private static async Task<IResult> OpenLocationAsync(
        int id, HttpContext context, ProspectLocationStore store, CancellationToken cancellationToken) =>
        await store.OpenAsync(context.GetStaffMember(), id, cancellationToken) switch
        {
            { LocationId: { } locationId } => Results.Ok(new OpenedLocation(locationId)),
            { Status: OpenProspectLocationStatus.NotFound } => Results.NotFound(),
            _ => Results.Conflict()
        };

    /// <summary>Answers 409 when Head Office closed the prospect or it became a customer.</summary>
    private static async Task<IResult> RateAsync(
        int id, RateProspect request, ClaimsPrincipal user, ProspectStore store, CancellationToken cancellationToken)
    {
        if (ReadRating(request.Susceptibility, request.Notes, nameof(request.Notes), out Susceptibility susceptibility, out string? why)
            is { } problem)
            return problem;

        string repId = user.FindFirstValue("sub")!;
        return await store.RateAsync(repId, id, susceptibility, why, cancellationToken) is { } rating ? Results.Ok(rating)
            : await store.FindAsync(repId, id, cancellationToken) is null ? Results.NotFound()
            : Results.Conflict();
    }

    /// <summary>
    ///     Takes what a rep changed about a prospect on a tablet, whatever happened to the prospect since. Only answers 410
    ///     when Head Office deleted the location type.
    /// </summary>
    private static async Task<IResult> UpdateAsync(
        UpdateProspect request, ClaimsPrincipal user, ProspectStore store, CancellationToken cancellationToken)
    {
        if (request.Captured is not { } captured)
            return ValidationProblems.SingleField(
                nameof(request.Captured), "Say when the prospect was changed, and with which snapshot.");
        if (request is not { Seen: { } seen, Chosen: { } chosen })
            return ValidationProblems.SingleField(
                nameof(request.Chosen), "Give the details that the rep saw and those that they chose.");
        chosen = Clean(chosen);
        if (FindProblem(chosen) is { } problem)
            return problem;
        string? why = null;
        if (request.Susceptibility is not null &&
            ReadRating(
                request.Susceptibility, request.SusceptibilityNotes, nameof(request.SusceptibilityNotes), out _, out why)
                is { } ratingProblem)
            return ratingProblem;

        UpdateProspectResult result = await store.UpdateOfflineAsync(
            user.FindFirstValue("sub")!,
            new ProspectUpdate(
                request.ProspectSubmissionId, Clean(seen), chosen, request.Susceptibility, why, captured),
            cancellationToken);
        return result.Status switch
        {
            UpdateProspectStatus.NotFound => Results.NotFound(),
            UpdateProspectStatus.TypeNotFound => Results.StatusCode(StatusCodes.Status410Gone),
            UpdateProspectStatus.NotInSnapshot => ValidationProblems.SingleField(
                nameof(request.Captured), "Name a snapshot of yours."),
            UpdateProspectStatus.Saved => Results.Ok(result.Saved),
            _ => throw new UnreachableException($"Unexpected {nameof(UpdateProspectStatus)}: {result.Status}.")
        };
    }

    private static ProspectDetails Clean(ProspectDetails details) => details with
    {
        Address = CustomerDirectory.CleanAddress(details.Address),
        MainContact = CompetitorNoteRequest.CleanText(details.MainContact)
    };

    private static IResult? FindProblem(ProspectDetails details) =>
        details.Address?.Length > ProspectRules.MaxAddressLength
            ? ValidationProblems.SingleField(
                nameof(details.Address), $"Use at most {ProspectRules.MaxAddressLength} characters.")
            : details.MainContact?.Length > CustomerDirectory.MaxNameLength
                ? ValidationProblems.SingleField(
                    nameof(details.MainContact), $"Use at most {CustomerDirectory.MaxNameLength} characters.")
                : null;

    /// <summary>A rep can visit a business anywhere, so these are not only the towns that they cover.</summary>
    private static async Task<IResult> FindTownsAsync(
        string? startsWith, GeographyStore store, CancellationToken cancellationToken) =>
        NameRules.Validate(startsWith, GeographyLevel.MaxNameLength, out string prefix) ??
        Results.Ok(await store.FindTownsAsync(prefix, cancellationToken));

    /// <summary>
    ///     Answers 409 when the lead is scheduled, dead or converted, or when the submission id was used for a prospect
    ///     that says something else. Answers 422 when the rep may not see a product or a category that it is linked to. One
    ///     from a tablet is saved whatever happened to the lead, the products or the town since, and only answers 410 when
    ///     Head Office deleted the town.
    /// </summary>
    private static async Task<IResult> CreateAsync(
        CreateProspect request, HttpContext context, ProspectStore store, RepStore reps, CancellationToken cancellationToken)
    {
        if (request.SubmissionId == Guid.Empty)
            return ValidationProblems.SingleField(nameof(request.SubmissionId), "Give a submission id.");
        if (NameRules.Validate(request.Name, CustomerDirectory.MaxNameLength, out string name) is { } problem)
            return problem;
        if (ReadRating(
                request.Susceptibility, request.SusceptibilityNotes, nameof(request.SusceptibilityNotes),
                out Susceptibility susceptibility, out string? why) is { } ratingProblem)
            return ratingProblem;
        if (CompetitorNoteRequest.Read(request.Sells, out CompetitorNoteEntry[] sells) is { } noteProblem)
            return ValidationProblems.SingleField(nameof(request.Sells), noteProblem);
        string? notes = CompetitorNoteRequest.CleanText(request.Notes);
        if (notes?.Length > ProspectRules.MaxNotesLength)
            return ValidationProblems.SingleField(
                nameof(request.Notes), $"Use at most {ProspectRules.MaxNotesLength} characters.");
        if (request.Captured is null ? request.LeadSubmissionId is not null : request.LeadId is not null)
            return ValidationProblems.SingleField(
                nameof(request.LeadId), "Give the lead's id on the website, and its submission id on a tablet.");
        PositionReading? position = null;
        if (request.Position is { } read)
        {
            if (read is not { Latitude: { } latitude, Longitude: { } longitude, AccuracyMetres: { } metres } ||
                !PositionRules.IsPosition(latitude, longitude) || !PositionRules.IsAccurate(metres))
                return ValidationProblems.SingleField(
                    nameof(request.Position), "Give a position that a device read closely enough.");
            position = new PositionReading(new GeoPosition(latitude, longitude), metres);
        }

        StaffMember rep = context.GetStaffMember();
        await reps.SaveAsync(rep, cancellationToken);
        CreateProspectResult result = await store.CreateAsync(
            rep.Id,
            new ProspectEntry(
                request.SubmissionId, request.LeadId, name, request.TownId, susceptibility, why, notes)
            {
                Sells = sells,
                Position = position,
                LeadSubmissionId = request.LeadSubmissionId,
                Captured = request.Captured
            },
            cancellationToken);
        return result.Status switch
        {
            CreateProspectStatus.LeadNotFound => Results.NotFound(),
            CreateProspectStatus.NotInSnapshot => ValidationProblems.SingleField(
                nameof(request.Captured), "Name a snapshot of yours."),
            CreateProspectStatus.TownNotFound when request.Captured is not null =>
                Results.StatusCode(StatusCodes.Status410Gone),
            CreateProspectStatus.TownNotFound => ValidationProblems.SingleField(nameof(request.TownId), "Choose a town."),
            CreateProspectStatus.ProductUnavailable => Results.UnprocessableEntity(),
            CreateProspectStatus.Refused => Results.Conflict(),
            CreateProspectStatus.Created when request.Captured is not null => Results.Ok(new SavedCapture(
                result.Prospect!.Id, result.IsWithoutLead ? [CaptureChange.LeadSettled] : [])),
            CreateProspectStatus.Created => Results.Ok(result.Prospect),
            _ => throw new UnreachableException($"Unexpected {nameof(CreateProspectStatus)}: {result.Status}.")
        };
    }

    /// <summary>Returns the problem to send back when the rep chose nothing or wrote too much.</summary>
    private static IResult? ReadRating(
        Susceptibility? chosen, string? notes, string notesField, out Susceptibility susceptibility, out string? why)
    {
        susceptibility = chosen.GetValueOrDefault();
        why = CompetitorNoteRequest.CleanText(notes);
        return !Enum.IsDefined(susceptibility) ? ValidationProblems.SingleField("Susceptibility", "Choose High, Medium or Low.")
            : why?.Length > ProspectRules.MaxSusceptibilityNotesLength
                ? ValidationProblems.SingleField(
                    notesField, $"Use at most {ProspectRules.MaxSusceptibilityNotesLength} characters.")
                : null;
    }
}

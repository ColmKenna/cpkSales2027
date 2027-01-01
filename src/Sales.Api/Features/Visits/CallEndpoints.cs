using System.Diagnostics;
using System.Security.Claims;
using Sales.Api.Auth;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Prospecting;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints a rep uses to record or correct a call and to find products for it. The caller is always the rep.</summary>
internal static class CallEndpoints
{
    private sealed record SaveCall(
        Guid SubmissionId, CallChannel Channel, string? PitchNotes, StockEntry[]? Stock, OrderEntry[]? Order,
        CompetitorNoteRequest[]? CompetitorNotes, int? FollowUpOf, ReplacedProduct[]? Replaced, int[]? OutcomeIds,
        int? OneOffVisitId, RangeChange[]? RangeChanges, OfflineCapture? Captured);

    private sealed record CorrectCall(
        int Revision, CallChannel Channel, string? PitchNotes, StockEntry[]? Stock, CompetitorNoteText[]? CompetitorNotes,
        int[]? OutcomeIds, int[]? RangeIds);

    private sealed record SavedCall(int Id, CallChannel Channel);

    /// <param name="Changes">What had changed by the time that it was sent. The call was saved all the same.</param>
    private sealed record SentCall(int Id, CallChannel Channel, IReadOnlyList<CaptureChange> Changes)
    {
        /// <summary>See <see cref="ProspectPlace.OwnLocationId" />. Null for a call that was not sent for a prospect.</summary>
        public int? LocationId { get; init; }
    }

    public static void MapCallEndpoints(this RouteGroupBuilder rep)
    {
        rep.MapPost("/locations/{locationId:int}/calls", SaveAsync);
        rep.MapPost("/prospects/{prospectId:guid}/calls", SaveAtProspectAsync);
        rep.MapPut("/locations/{locationId:int}/calls/{callId:int}", CorrectAsync);
        rep.MapGet("/locations/{locationId:int}/campaigns", ReadCampaignsAsync);
        rep.MapGet("/locations/{locationId:int}/one-offs", ReadOneOffsAsync);
        rep.MapGet("/locations/{locationId:int}/reviewed-ranges", ReadReviewedRangesAsync);
        rep.MapGet("/locations/{locationId:int}/suggested-stock", SuggestStockAsync);
        rep.MapGet("/locations/{locationId:int}/low-stock-levels", ReadLowStockLevelsAsync);
        rep.MapGet("/locations/{locationId:int}/calls/{callId:int}/follow-up", StartFollowUpAsync);
        rep.MapGet("/products", SearchProductsAsync);
        rep.MapGet("/products/categories", ReadCategoriesAsync);
        rep.MapGet("/products/ranges", ReadRangesAsync);
        rep.MapGet("/products/named", ReadProductsAsync);
    }

    private static async Task<IResult> SaveAsync(
        int locationId, SaveCall request, ClaimsPrincipal user, CallStore store, CancellationToken cancellationToken)
    {
        if (ReadSubmission(request, out CallSubmission submission) is { } problem)
            return problem;

        string repId = user.FindFirstValue("sub")!;
        SaveCallResult result = await store.SaveAsync(locationId, repId, submission, cancellationToken);
        return result.CallId is not { } callId ? DescribeFailure(result.Status)
            : Results.Ok(submission.Captured is null
                ? new SavedCall(callId, submission.Channel)
                : new SentCall(
                    callId, submission.Channel, await store.ReadChangesAsync(callId, repId, cancellationToken)));
    }

    /// <summary>
    ///     Takes a call that a rep recorded at their prospect with a tablet, whatever happened to the prospect since. The
    ///     tablet can have saved the prospect itself, and need not know a location for it.
    /// </summary>
    /// <param name="prospectId">See <see cref="Prospect.SubmissionId" />.</param>
    private static async Task<IResult> SaveAtProspectAsync(
        Guid prospectId,
        SaveCall request,
        HttpContext context,
        CallStore store,
        ProspectLocationStore prospects,
        CancellationToken cancellationToken)
    {
        if (ReadSubmission(request, out CallSubmission submission) is { } problem)
            return problem;
        if (submission.Captured is null)
            return ValidationProblems.SingleField(
                nameof(SaveCall.Captured), "Say when the call was recorded, and with which snapshot.");

        StaffMember rep = context.GetStaffMember();
        if (await prospects.FindPlaceAsync(rep, prospectId, cancellationToken) is not { } place)
            return Results.NotFound();

        SaveCallResult result = await store.SaveAsync(
            place.LocationId, rep.Id, submission with { ProspectId = prospectId }, cancellationToken);
        return result.CallId is not { } callId ? DescribeFailure(result.Status)
            : Results.Ok(new SentCall(
                callId,
                submission.Channel,
                place.AddTo(await store.ReadChangesAsync(callId, rep.Id, cancellationToken)))
            {
                LocationId = place.OwnLocationId
            });
    }

    /// <summary>Returns the problem to send back when the request is not a call that could be saved.</summary>
    private static IResult? ReadSubmission(SaveCall request, out CallSubmission submission)
    {
        string? noteProblem = CompetitorNoteRequest.Read(request.CompetitorNotes, out CompetitorNoteEntry[] notes);
        submission = new CallSubmission(
            request.SubmissionId,
            request.Channel,
            CompetitorNoteRequest.CleanText(request.PitchNotes),
            request.Stock ?? [],
            request.Order ?? [],
            request.FollowUpOf)
        {
            CompetitorNotes = notes,
            Replaced = request.Replaced ?? [],
            OutcomeIds = request.OutcomeIds ?? [],
            OneOffVisitId = request.OneOffVisitId,
            RangeChanges = request.RangeChanges ?? [],
            Captured = request.Captured
        };
        return noteProblem is not null ? ValidationProblems.SingleField(nameof(SaveCall.CompetitorNotes), noteProblem)
            : FindProblem(submission) is { } problem ? ValidationProblems.SingleField(problem.Field, problem.Message)
            : null;
    }

    private static IResult DescribeFailure(SaveCallStatus status) =>
        status switch
        {
            SaveCallStatus.NotAssigned => Results.NotFound(),
            SaveCallStatus.LocationClosed => Results.StatusCode(StatusCodes.Status410Gone),
            SaveCallStatus.OriginalNotFound => ValidationProblems.SingleField(
                nameof(SaveCall.FollowUpOf), "Follow up a call at this location."),
            SaveCallStatus.SavedDifferently => Results.Conflict(),
            SaveCallStatus.ProductUnavailable => Results.UnprocessableEntity(),
            SaveCallStatus.VisitChanged or SaveCallStatus.RangesChanged =>
                Results.StatusCode(StatusCodes.Status412PreconditionFailed),
            SaveCallStatus.NotInSnapshot => ValidationProblems.SingleField(
                nameof(SaveCall.Captured), "Name a snapshot of yours that has the location."),
            _ => throw new UnreachableException($"Unexpected {nameof(SaveCallStatus)}: {status}.")
        };

    private static async Task<IResult> CorrectAsync(
        int locationId,
        int callId,
        CorrectCall request,
        ClaimsPrincipal user,
        CallCorrectionStore store,
        CancellationToken cancellationToken)
    {
        // Leaving a product, a note, an outcome or a range out removes it, so leaving out the whole list must not look like that.
        string? notes = CompetitorNoteRequest.CleanText(request.PitchNotes);
        (string Field, string Message)? problem = request.Stock is null
            ? (nameof(CorrectCall.Stock), "Give the products that stay on the call.")
            : request.CompetitorNotes is null || request.CompetitorNotes.Any(note => note is null)
                ? (nameof(CorrectCall.CompetitorNotes), "Give the competitor notes that stay on the call.")
                : request.OutcomeIds is null
                    ? (nameof(CorrectCall.OutcomeIds), "Give the campaign outcomes that stay on the call.")
                : request.RangeIds is null
                    ? (nameof(CorrectCall.RangeIds), "Give the ranges that stay on the call.")
                : FindProblem(request.Channel, notes, request.Stock) ?? FindPhoneProblem(request.Channel, request.Stock);
        if (problem is not null)
            return ValidationProblems.SingleField(problem.Value.Field, problem.Value.Message);

        CompetitorNoteText[] competitorNotes =
            [.. request.CompetitorNotes!.Select(note => note with { Text = CompetitorNoteRequest.CleanText(note.Text) ?? "" })];
        if (competitorNotes.DistinctBy(note => note.Number).Count() != competitorNotes.Length)
            return ValidationProblems.SingleField(nameof(CorrectCall.CompetitorNotes), "Give each note once.");
        if (competitorNotes.Select(note => CompetitorNoteRequest.FindTextProblem(note.Text)).FirstOrDefault(p => p is not null) is { } wrong)
            return ValidationProblems.SingleField(nameof(CorrectCall.CompetitorNotes), wrong);

        CorrectCallStatus status = await store.CorrectAsync(
            locationId,
            user.FindFirstValue("sub")!,
            callId,
            new CallCorrection(request.Revision, request.Channel, notes, request.Stock!)
            {
                CompetitorNotes = competitorNotes,
                OutcomeIds = [.. request.OutcomeIds!.Distinct()],
                RangeIds = [.. request.RangeIds!.Distinct()]
            },
            cancellationToken);
        return status switch
        {
            CorrectCallStatus.NotFound => Results.NotFound(),
            CorrectCallStatus.Changed => Results.Conflict(),
            CorrectCallStatus.ProductUnavailable => Results.UnprocessableEntity(),
            CorrectCallStatus.AddsSomething => ValidationProblems.SingleField(
                nameof(CorrectCall.Stock), "Record what you want to add on a follow-up call."),
            CorrectCallStatus.NothingLeft => ValidationProblems.SingleField(
                nameof(CorrectCall.Stock), "Keep at least one thing from the call."),
            CorrectCallStatus.Corrected => Results.Ok(new SavedCall(callId, request.Channel)),
            _ => throw new UnreachableException($"Unexpected {nameof(CorrectCallStatus)}: {status}.")
        };
    }

    private static (string Field, string Message)? FindProblem(CallSubmission call)
    {
        if (call.SubmissionId == Guid.Empty)
            return (nameof(SaveCall.SubmissionId), "Give the call an id.");
        if (FindProblem(call.Channel, call.PitchNotes, call.Stock) is { } problem)
            return problem;
        if (call.Captured is not null && call.Order.Count > 0)
            return (nameof(SaveCall.Captured), "Send tablet orders separately from calls.");
        if (OrderEntry.FindProblem(call.Order) is { } orderProblem)
            return (nameof(SaveCall.Order), orderProblem);
        if (call.Stock.Select(line => line.ProductId).Union(call.Order.Select(line => line.ProductId)).Count() >
            CallLimits.MaxProducts)
            return (nameof(SaveCall.Stock), $"Enter up to {CallLimits.MaxProducts} products.");

        if (call.Replaced.Any(replaced => replaced.ProductId == replaced.ReplacementId ||
                call.Order.All(line => line.ProductId != replaced.ReplacementId)))
            return (nameof(SaveCall.Replaced), "Order each replacement, and not instead of itself.");
        if (call.Replaced.DistinctBy(replaced => replaced.ProductId).Count() > CallLimits.MaxProducts)
            return (nameof(SaveCall.Replaced), $"Replace up to {CallLimits.MaxProducts} products.");

        if (call.OutcomeIds.Distinct().Count() != call.OutcomeIds.Count)
            return (nameof(SaveCall.OutcomeIds), "Give each outcome once.");

        if (call.RangeChanges.Count > CallLimits.MaxRangeChanges)
            return (nameof(SaveCall.RangeChanges), $"Propose up to {CallLimits.MaxRangeChanges} range changes.");
        if (call.RangeChanges.Any(change => !Enum.IsDefined(change.Kind)) ||
            call.RangeChanges.DistinctBy(change => change.RangeId).Count() != call.RangeChanges.Count)
            return (nameof(SaveCall.RangeChanges), "Give each range once, to assign or to remove.");

        if (call.PitchNotes is null && call.CompetitorNotes.Count == 0 && call.OutcomeIds.Count == 0 &&
            call.RangeChanges.Count == 0 && call.Stock.All(IsBlank))
            return (nameof(SaveCall.PitchNotes), "Record at least one thing from the call.");

        return FindPhoneProblem(call.Channel, call.Stock);
    }

    /// <summary>Checks what a new call and a correction have in common.</summary>
    private static (string Field, string Message)? FindProblem(
        CallChannel channel, string? pitchNotes, IReadOnlyList<StockEntry> stock)
    {
        if (!Enum.IsDefined(channel))
            return (nameof(SaveCall.Channel), "Choose In person or Phone.");
        if (pitchNotes?.Length > CallLimits.MaxPitchNotesLength)
            return (nameof(SaveCall.PitchNotes), $"Enter up to {CallLimits.MaxPitchNotesLength} characters.");
        if (stock.Any(line => line is null))
            return (nameof(SaveCall.Stock), "Leave out empty lines.");
        if (stock.DistinctBy(line => line.ProductId).Count() != stock.Count)
            return (nameof(SaveCall.Stock), "Enter each product once.");
        if (stock.Any(line => line.Count < 0))
            return (nameof(SaveCall.Stock), "Enter 0 or more.");
        if (stock.Any(line => !Enum.IsDefined(line.Unit) ||
                (line.Count is { } count && !Quantities.IsCount(count, line.Unit == UnitOfMeasure.Each))))
            return (nameof(SaveCall.Stock),
                $"Enter whole numbers for Each, and up to {Quantities.MaxDecimals} decimal places for a measure.");

        return null;
    }

    private static (string Field, string Message)? FindPhoneProblem(
        CallChannel channel, IReadOnlyList<StockEntry> stock) =>
        channel == CallChannel.Phone && stock.Any(IsBlank)
            ? (nameof(SaveCall.Stock), "Mark each product low or enter a count.")
            : null;

    // During a visit, a line without either means that the rep did not check the product.
    private static bool IsBlank(StockEntry line) => line is { Count: null, IsLow: false };

    /// <param name="outcomeId">What the rep has chosen, so that the answer has those campaigns too.</param>
    private static async Task<IResult> ReadCampaignsAsync(
        int locationId,
        int[] outcomeId,
        ClaimsPrincipal user,
        CallStore store,
        CancellationToken cancellationToken) =>
        await store.ReadCampaignsAsync(
            locationId, user.FindFirstValue("sub")!, outcomeId, cancellationToken) is { } campaigns
            ? Results.Ok(campaigns)
            : Results.NotFound();

    /// <param name="chosenId">The one-off that the rep has chosen, so that the answer has it too.</param>
    private static async Task<IResult> ReadOneOffsAsync(
        int locationId, int? chosenId, ClaimsPrincipal user, CallStore store, CancellationToken cancellationToken) =>
        await store.ReadOneOffsAsync(
            locationId, user.FindFirstValue("sub")!, chosenId, cancellationToken) is { } oneOffs
            ? Results.Ok(oneOffs)
            : Results.NotFound();

    private static async Task<IResult> ReadReviewedRangesAsync(
        int locationId, ClaimsPrincipal user, CallStore store, CancellationToken cancellationToken) =>
        await store.ReadReviewedRangesAsync(locationId, user.FindFirstValue("sub")!, cancellationToken) is { } ranges
            ? Results.Ok(ranges)
            : Results.NotFound();

    private static async Task<IResult> SuggestStockAsync(
        int locationId, ClaimsPrincipal user, StockSuggestionStore store, CancellationToken cancellationToken) =>
        await store.ReadAsync(locationId, user.FindFirstValue("sub")!, cancellationToken) is { } suggested
            ? Results.Ok(suggested)
            : Results.NotFound();

    private static async Task<IResult> ReadLowStockLevelsAsync(
        int locationId,
        Guid[] id,
        ClaimsPrincipal user,
        LowStockLevelStore store,
        CancellationToken cancellationToken)
    {
        if (id.Length > CallLimits.MaxProducts)
            return Results.BadRequest();
        return await store.ReadAsync(locationId, user.FindFirstValue("sub")!, id, cancellationToken) is { } levels
            ? Results.Ok(levels)
            : Results.NotFound();
    }

    private static async Task<IResult> StartFollowUpAsync(
        int locationId,
        int callId,
        ClaimsPrincipal user,
        StockSuggestionStore store,
        CancellationToken cancellationToken) =>
        await store.ReadFollowUpAsync(locationId, user.FindFirstValue("sub")!, callId, cancellationToken) is { } start
            ? Results.Ok(start)
            : Results.NotFound();

    /// <param name="locationId">The location to show prices for. The answer has base prices without one.</param>
    /// <param name="separateAgreed">Whether to list the products of the Agreed Ranges of the location's chain by range.</param>
    /// <param name="excludeOutside">Whether to leave out what is outside the rep's ranges, except in those Agreed Ranges.</param>
    private static async Task<IResult> SearchProductsAsync(
        int? locationId,
        string? search,
        int? categoryId,
        int? rangeId,
        int? brandId,
        string? cursor,
        ClaimsPrincipal user,
        RepProductStore store,
        DraftOrderStore orders,
        CancellationToken cancellationToken,
        bool excludeUnavailable = false,
        bool separateAgreed = false,
        bool excludeOutside = false) =>
        search?.Length > CatalogLimits.MaxNameLength ||
        (cursor is not null && !RepProductStore.TryParseCursor(cursor, out _))
            ? Results.BadRequest()
            : Results.Ok(await store.SearchAsync(
                user.FindFirstValue("sub")!, search, categoryId, rangeId, brandId, cursor, excludeUnavailable,
                await FindPricedLocationAsync(locationId, user, orders, cancellationToken), separateAgreed,
                excludeOutside: excludeOutside, cancellationToken: cancellationToken));

    private static async Task<IResult> ReadCategoriesAsync(
        ClaimsPrincipal user, RepProductStore store, CancellationToken cancellationToken) =>
        Results.Ok(await store.ReadCategoriesAsync(user.FindFirstValue("sub")!, cancellationToken));

    private static async Task<IResult> ReadRangesAsync(
        ClaimsPrincipal user, RepProductStore store, CancellationToken cancellationToken) =>
        Results.Ok(await store.ReadRangesAsync(user.FindFirstValue("sub")!, cancellationToken));

    /// <param name="locationId">The location to show prices for. The answer has base prices without one.</param>
    private static async Task<IResult> ReadProductsAsync(
        int? locationId,
        Guid[] id,
        ClaimsPrincipal user,
        RepProductStore store,
        DraftOrderStore orders,
        CancellationToken cancellationToken) =>
        id.Length > CallLimits.MaxProducts
            ? Results.BadRequest()
            : Results.Ok(await store.ReadAtAsync(
                await FindPricedLocationAsync(locationId, user, orders, cancellationToken),
                user.FindFirstValue("sub")!,
                id,
                cancellationToken));

    /// <summary>
    ///     Returns null when the caller may not see the prices there. They then get base prices, so that a page that was
    ///     open when the location was assigned to someone else still works.
    /// </summary>
    private static async Task<int?> FindPricedLocationAsync(
        int? locationId, ClaimsPrincipal user, DraftOrderStore orders, CancellationToken cancellationToken) =>
        locationId is { } id && await orders.CanSeePricesAsync(id, user.FindFirstValue("sub")!, cancellationToken)
            ? id
            : null;
}

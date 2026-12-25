using System.Security.Claims;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints a rep uses to record or correct a call and to find products for it. The caller is always the rep.</summary>
internal static class CallEndpoints
{
    private sealed record SaveCall(
        Guid SubmissionId, CallChannel Channel, string? PitchNotes, StockEntry[]? Stock, OrderEntry[]? Order,
        CompetitorNoteRequest[]? CompetitorNotes, int? FollowUpOf, ReplacedProduct[]? Replaced);

    private sealed record CompetitorNoteRequest(
        string? Text, CompetitorNoteLink Link, Guid[]? ProductIds, int? CategoryId);

    private sealed record CorrectCall(
        int Revision, CallChannel Channel, string? PitchNotes, StockEntry[]? Stock, CompetitorNoteText[]? CompetitorNotes);

    private sealed record SavedCall(int Id, CallChannel Channel);

    public static void MapCallEndpoints(this RouteGroupBuilder rep)
    {
        rep.MapPost("/locations/{locationId:int}/calls", SaveAsync);
        rep.MapPut("/locations/{locationId:int}/calls/{callId:int}", CorrectAsync);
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
        if (request.CompetitorNotes?.Any(note => note is null) == true)
            return ValidationProblems.SingleField(nameof(SaveCall.CompetitorNotes), "Leave out empty notes.");

        var submission = new CallSubmission(
            request.SubmissionId,
            request.Channel,
            CleanNotes(request.PitchNotes),
            request.Stock ?? [],
            request.Order ?? [],
            request.FollowUpOf)
        {
            CompetitorNotes =
            [
                .. (request.CompetitorNotes ?? []).Select(note => new CompetitorNoteEntry(
                    CleanNotes(note.Text) ?? "", note.Link, note.ProductIds ?? [], note.CategoryId))
            ],
            Replaced = request.Replaced ?? []
        };
        if (FindProblem(submission) is { } problem)
            return ValidationProblems.SingleField(problem.Field, problem.Message);

        SaveCallResult result = await store.SaveAsync(
            locationId, user.FindFirstValue("sub")!, submission, cancellationToken);
        return result.Status switch
        {
            SaveCallStatus.NotAssigned => Results.NotFound(),
            SaveCallStatus.LocationClosed => Results.StatusCode(StatusCodes.Status410Gone),
            SaveCallStatus.OriginalNotFound => ValidationProblems.SingleField(
                nameof(SaveCall.FollowUpOf), "Follow up a call at this location."),
            SaveCallStatus.SavedDifferently => Results.Conflict(),
            SaveCallStatus.ProductUnavailable => Results.UnprocessableEntity(),
            _ => Results.Ok(new SavedCall(result.CallId!.Value, submission.Channel))
        };
    }

    private static async Task<IResult> CorrectAsync(
        int locationId,
        int callId,
        CorrectCall request,
        ClaimsPrincipal user,
        CallCorrectionStore store,
        CancellationToken cancellationToken)
    {
        // Leaving a product or a note out removes it, so leaving out the whole list must not look like that.
        string? notes = CleanNotes(request.PitchNotes);
        (string Field, string Message)? problem = request.Stock is null
            ? (nameof(CorrectCall.Stock), "Give the products that stay on the call.")
            : request.CompetitorNotes is null || request.CompetitorNotes.Any(note => note is null)
                ? (nameof(CorrectCall.CompetitorNotes), "Give the competitor notes that stay on the call.")
                : FindProblem(request.Channel, notes, request.Stock) ?? FindPhoneProblem(request.Channel, request.Stock);
        if (problem is not null)
            return ValidationProblems.SingleField(problem.Value.Field, problem.Value.Message);

        CompetitorNoteText[] competitorNotes =
            [.. request.CompetitorNotes!.Select(note => note with { Text = CleanNotes(note.Text) ?? "" })];
        if (competitorNotes.DistinctBy(note => note.Number).Count() != competitorNotes.Length)
            return ValidationProblems.SingleField(nameof(CorrectCall.CompetitorNotes), "Give each note once.");
        if (competitorNotes.Select(note => FindTextProblem(note.Text)).FirstOrDefault(p => p is not null) is { } wrong)
            return ValidationProblems.SingleField(nameof(CorrectCall.CompetitorNotes), wrong);

        CorrectCallStatus status = await store.CorrectAsync(
            locationId,
            user.FindFirstValue("sub")!,
            callId,
            new CallCorrection(request.Revision, request.Channel, notes, request.Stock!)
            {
                CompetitorNotes = competitorNotes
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
            _ => Results.Ok(new SavedCall(callId, request.Channel))
        };
    }

    // Forms send two characters for a line break, which would count twice towards the limit.
    private static string? CleanNotes(string? notes) =>
        notes?.ReplaceLineEndings("\n").Trim() is { Length: > 0 } cleaned ? cleaned : null;

    private static (string Field, string Message)? FindProblem(CallSubmission call)
    {
        if (call.SubmissionId == Guid.Empty)
            return (nameof(SaveCall.SubmissionId), "Give the call an id.");
        if (FindProblem(call.Channel, call.PitchNotes, call.Stock) is { } problem)
            return problem;
        if (call.Order.Any(line => line is null))
            return (nameof(SaveCall.Order), "Leave out empty lines.");
        if (call.Order.DistinctBy(line => line.ProductId).Count() != call.Order.Count)
            return (nameof(SaveCall.Order), "Enter each product once.");
        if (call.Order.Any(line =>
                !Enum.IsDefined(line.Unit) || !ProductMeasure.AnyIn(line.Unit).Allows(line.Quantity)))
            return (nameof(SaveCall.Order),
                $"Enter a quantity up to {CallLimits.MaxOrderQuantity}, in whole numbers for Each.");
        if (call.Stock.Select(line => line.ProductId).Union(call.Order.Select(line => line.ProductId)).Count() >
            CallLimits.MaxProducts)
            return (nameof(SaveCall.Stock), $"Enter up to {CallLimits.MaxProducts} products.");

        if (call.Replaced.Any(replaced => replaced.ProductId == replaced.ReplacementId ||
                call.Order.All(line => line.ProductId != replaced.ReplacementId)))
            return (nameof(SaveCall.Replaced), "Order each replacement, and not instead of itself.");
        if (call.Replaced.DistinctBy(replaced => replaced.ProductId).Count() > CallLimits.MaxProducts)
            return (nameof(SaveCall.Replaced), $"Replace up to {CallLimits.MaxProducts} products.");

        if (call.CompetitorNotes.Count > CallLimits.MaxCompetitorNotes)
            return (nameof(SaveCall.CompetitorNotes), $"Enter up to {CallLimits.MaxCompetitorNotes} competitor notes.");
        if (call.CompetitorNotes.Select(FindProblem).FirstOrDefault(p => p is not null) is { } noteProblem)
            return (nameof(SaveCall.CompetitorNotes), noteProblem);

        if (call.PitchNotes is null && call.CompetitorNotes.Count == 0 && call.Stock.All(IsBlank))
            return (nameof(SaveCall.PitchNotes), "Record at least one thing from the call.");

        return FindPhoneProblem(call.Channel, call.Stock);
    }

    private static string? FindProblem(CompetitorNoteEntry note)
    {
        if (FindTextProblem(note.Text) is { } problem)
            return problem;
        if (!Enum.IsDefined(note.Link))
            return "Choose None, Products or Category.";
        if (note.Link == CompetitorNoteLink.Products
                ? note.ProductIds.Count is 0 or > CallLimits.MaxCompetitorNoteProducts
                : note.ProductIds.Count > 0)
            return $"Give 1 to {CallLimits.MaxCompetitorNoteProducts} products for a note about products, and none for another.";
        if (note.ProductIds.Distinct().Count() != note.ProductIds.Count)
            return "Enter each product once in a note.";
        return note.Link == CompetitorNoteLink.Category == note.CategoryId is null
            ? "Give a category for a note about a category, and none for another."
            : null;
    }

    private static string? FindTextProblem(string text) =>
        text.Length is 0 or > CallLimits.MaxCompetitorNoteLength
            ? $"Enter each competitor note in up to {CallLimits.MaxCompetitorNoteLength} characters."
            : null;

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
    private static async Task<IResult> SearchProductsAsync(
        int? locationId,
        string? search,
        int? categoryId,
        int? rangeId,
        int? brandId,
        int? pages,
        ClaimsPrincipal user,
        RepProductStore store,
        DraftOrderStore orders,
        CancellationToken cancellationToken,
        bool excludeUnavailable = false) =>
        search?.Length > CatalogLimits.MaxNameLength ||
        pages is < 1 or > CallLimits.MaxProductPages
            ? Results.BadRequest()
            : Results.Ok(await store.SearchAsync(
                user.FindFirstValue("sub")!, search, categoryId, rangeId, brandId, pages ?? 1, excludeUnavailable,
                await FindPricedLocationAsync(locationId, user, orders, cancellationToken), cancellationToken));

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

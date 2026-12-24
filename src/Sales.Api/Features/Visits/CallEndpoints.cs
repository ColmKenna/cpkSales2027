using System.Security.Claims;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints a rep uses to record or correct a call and to find products for it. The caller is always the rep.</summary>
internal static class CallEndpoints
{
    private sealed record SaveCall(
        Guid SubmissionId, CallChannel Channel, string? PitchNotes, StockEntry[]? Stock, OrderEntry[]? Order,
        int? FollowUpOf);

    private sealed record CorrectCall(int Revision, CallChannel Channel, string? PitchNotes, StockEntry[]? Stock);

    private sealed record SavedCall(int Id, CallChannel Channel);

    public static void MapCallEndpoints(this RouteGroupBuilder rep)
    {
        rep.MapPost("/locations/{locationId:int}/calls", SaveAsync);
        rep.MapPut("/locations/{locationId:int}/calls/{callId:int}", CorrectAsync);
        rep.MapGet("/locations/{locationId:int}/suggested-stock", SuggestStockAsync);
        rep.MapGet("/locations/{locationId:int}/calls/{callId:int}/follow-up", StartFollowUpAsync);
        rep.MapGet("/products", SearchProductsAsync);
        rep.MapGet("/products/categories", ReadCategoriesAsync);
        rep.MapGet("/products/named", ReadProductsAsync);
    }

    private static async Task<IResult> SaveAsync(
        int locationId, SaveCall request, ClaimsPrincipal user, CallStore store, CancellationToken cancellationToken)
    {
        var submission = new CallSubmission(
            request.SubmissionId,
            request.Channel,
            CleanNotes(request.PitchNotes),
            request.Stock ?? [],
            request.Order ?? [],
            request.FollowUpOf);
        if (FindProblem(submission) is { } problem)
            return Refuse(problem.Field, problem.Message);

        SaveCallResult result = await store.SaveAsync(
            locationId, user.FindFirstValue("sub")!, submission, cancellationToken);
        return result.Status switch
        {
            SaveCallStatus.NotAssigned => Results.NotFound(),
            SaveCallStatus.OriginalNotFound => Refuse(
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
        // Leaving a product out removes it, so leaving out the whole list must not look like that.
        string? notes = CleanNotes(request.PitchNotes);
        (string Field, string Message)? problem = request.Stock is null
            ? (nameof(CorrectCall.Stock), "Give the products that stay on the call.")
            : FindProblem(request.Channel, notes, request.Stock) ?? FindPhoneProblem(request.Channel, request.Stock);
        if (problem is not null)
            return Refuse(problem.Value.Field, problem.Value.Message);

        CorrectCallStatus status = await store.CorrectAsync(
            locationId,
            user.FindFirstValue("sub")!,
            callId,
            new CallCorrection(request.Revision, request.Channel, notes, request.Stock!),
            cancellationToken);
        return status switch
        {
            CorrectCallStatus.NotFound => Results.NotFound(),
            CorrectCallStatus.Changed => Results.Conflict(),
            CorrectCallStatus.ProductUnavailable => Results.UnprocessableEntity(),
            CorrectCallStatus.AddsSomething =>
                Refuse(nameof(CorrectCall.Stock), "Record what you want to add on a follow-up call."),
            CorrectCallStatus.NothingLeft =>
                Refuse(nameof(CorrectCall.Stock), "Keep at least one thing from the call."),
            _ => Results.Ok(new SavedCall(callId, request.Channel))
        };
    }

    private static IResult Refuse(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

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

        if (call.PitchNotes is null && call.Stock.All(IsBlank))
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

    private static async Task<IResult> SuggestStockAsync(
        int locationId, ClaimsPrincipal user, StockSuggestionStore store, CancellationToken cancellationToken) =>
        await store.ReadAsync(locationId, user.FindFirstValue("sub")!, cancellationToken) is { } suggested
            ? Results.Ok(suggested)
            : Results.NotFound();

    private static async Task<IResult> StartFollowUpAsync(
        int locationId,
        int callId,
        ClaimsPrincipal user,
        StockSuggestionStore store,
        CancellationToken cancellationToken) =>
        await store.ReadFollowUpAsync(locationId, user.FindFirstValue("sub")!, callId, cancellationToken) is { } start
            ? Results.Ok(start)
            : Results.NotFound();

    private static async Task<IResult> SearchProductsAsync(
        string? search,
        int? categoryId,
        int? pages,
        ClaimsPrincipal user,
        RepProductStore store,
        CancellationToken cancellationToken) =>
        search?.Length > CatalogLimits.MaxNameLength ||
        pages is < 1 or > CallLimits.MaxProductPages
            ? Results.BadRequest()
            : Results.Ok(await store.SearchAsync(
                user.FindFirstValue("sub")!, search, categoryId, pages ?? 1, cancellationToken));

    private static async Task<IResult> ReadCategoriesAsync(
        ClaimsPrincipal user, RepProductStore store, CancellationToken cancellationToken) =>
        Results.Ok(await store.ReadCategoriesAsync(user.FindFirstValue("sub")!, cancellationToken));

    private static async Task<IResult> ReadProductsAsync(
        Guid[] id, ClaimsPrincipal user, RepProductStore store, CancellationToken cancellationToken) =>
        id.Length > CallLimits.MaxProducts
            ? Results.BadRequest()
            : Results.Ok(await store.ReadAsync(user.FindFirstValue("sub")!, id, cancellationToken));
}

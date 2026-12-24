using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>The endpoints a rep uses to record a call and to find products for it. The caller is always the rep.</summary>
internal static class CallEndpoints
{
    private sealed record SaveCall(Guid SubmissionId, CallChannel Channel, string? PitchNotes, StockEntry[]? Stock);

    private sealed record SavedCall(int Id, CallChannel Channel);

    public static void MapCallEndpoints(this RouteGroupBuilder rep)
    {
        rep.MapPost("/locations/{locationId:int}/calls", SaveAsync);
        rep.MapGet("/products", SearchProductsAsync);
        rep.MapGet("/products/named", ReadProductsAsync);
    }

    private static async Task<IResult> SaveAsync(
        int locationId, SaveCall request, ClaimsPrincipal user, CallStore store, CancellationToken cancellationToken)
    {
        // Forms send two characters for a line break, which would count twice towards the limit.
        string? notes = request.PitchNotes?.ReplaceLineEndings("\n").Trim();
        var submission = new CallSubmission(
            request.SubmissionId, request.Channel, string.IsNullOrEmpty(notes) ? null : notes, request.Stock ?? []);
        if (FindProblem(submission) is { } problem)
            return Results.ValidationProblem(new Dictionary<string, string[]> { [problem.Field] = [problem.Message] });

        SaveCallResult result = await store.SaveAsync(
            locationId, user.FindFirstValue("sub")!, submission, cancellationToken);
        return result.Status switch
        {
            SaveCallStatus.NotAssigned => Results.NotFound(),
            SaveCallStatus.SavedDifferently => Results.Conflict(),
            SaveCallStatus.ProductUnavailable => Results.UnprocessableEntity(),
            _ => Results.Ok(new SavedCall(result.CallId!.Value, submission.Channel))
        };
    }

    private static (string Field, string Message)? FindProblem(CallSubmission call)
    {
        if (call.SubmissionId == Guid.Empty)
            return (nameof(SaveCall.SubmissionId), "Give the call an id.");
        if (!Enum.IsDefined(call.Channel))
            return (nameof(SaveCall.Channel), "Choose In person or Phone.");
        if (call.PitchNotes is null && call.Stock.Count == 0)
            return (nameof(SaveCall.PitchNotes), "Record at least one thing from the call.");
        if (call.PitchNotes?.Length > CallLimits.MaxPitchNotesLength)
            return (nameof(SaveCall.PitchNotes), $"Enter up to {CallLimits.MaxPitchNotesLength} characters.");

        // Counting stock during a visit arrives with the Stock Check in A1-006.
        if (call.Channel == CallChannel.InPerson && call.Stock.Count > 0)
            return (nameof(SaveCall.Stock), "Only a phone call can mention stock.");
        if (call.Stock.Count > CallLimits.MaxStockLines)
            return (nameof(SaveCall.Stock), $"Enter up to {CallLimits.MaxStockLines} products.");
        if (call.Stock.Any(line => line is null))
            return (nameof(SaveCall.Stock), "Leave out empty lines.");
        if (call.Stock.DistinctBy(line => line.ProductId).Count() != call.Stock.Count)
            return (nameof(SaveCall.Stock), "Enter each product once.");
        if (call.Stock.Any(line => line.Count < 0))
            return (nameof(SaveCall.Stock), "Enter 0 or more.");
        if (call.Stock.Any(line => line is { Count: null, IsLow: false }))
            return (nameof(SaveCall.Stock), "Mark each product low or enter a count.");

        return null;
    }

    private static async Task<IResult> SearchProductsAsync(
        string? search, ClaimsPrincipal user, RepProductStore store, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(search) || search.Length > CatalogLimits.MaxNameLength
            ? Results.BadRequest()
            : Results.Ok(await store.SearchAsync(user.FindFirstValue("sub")!, search, cancellationToken));

    private static async Task<IResult> ReadProductsAsync(
        Guid[] id, ClaimsPrincipal user, RepProductStore store, CancellationToken cancellationToken) =>
        id.Length > CallLimits.MaxStockLines
            ? Results.BadRequest()
            : Results.Ok(await store.ReadAsync(user.FindFirstValue("sub")!, id, cancellationToken));
}

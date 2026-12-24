using System.Globalization;
using System.Security.Claims;

namespace Sales.Api.Features.Visits;

/// <summary>
///     The endpoints Head Office uses to look at submitted orders and record what the warehouse sent. There is none
///     that accepts one, because the order cut-off does that.
/// </summary>
internal static class HeadOfficeOrderEndpoints
{
    private sealed record RecordDespatch(
        Guid SubmissionId, int Revision, DateOnly DespatchedOn, DespatchEntry[]? Lines);

    private sealed record RecordedDespatch(DespatchProgress Despatched);

    public static void MapHeadOfficeOrderEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder orders = headOffice.MapGroup("/orders");
        orders.MapGet("/", ListAsync);
        orders.MapGet("/{orderId:int}", FindAsync);
        orders.MapPost("/{orderId:int}/despatches", RecordDespatchAsync);
    }

    private static async Task<IResult> ListAsync(
        LocationOrderState state, int? after, HeadOfficeOrderStore store, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(state) || state == LocationOrderState.Draft)
            return Results.BadRequest();

        return await store.ListAsync(state, after, cancellationToken) is { } orders
            ? Results.Ok(orders)
            : Results.NotFound();
    }

    private static async Task<IResult> FindAsync(
        int orderId, HeadOfficeOrderStore store, CancellationToken cancellationToken) =>
        await store.FindAsync(orderId, cancellationToken) is { } order ? Results.Ok(order) : Results.NotFound();

    private static async Task<IResult> RecordDespatchAsync(
        int orderId,
        RecordDespatch request,
        ClaimsPrincipal user,
        DespatchStore store,
        CancellationToken cancellationToken)
    {
        if (request.SubmissionId == Guid.Empty)
            return Problem(nameof(request.SubmissionId), "Give the despatch an id.");
        if (request.Lines is not { Length: > 0 and <= CallLimits.MaxOrderLines } lines ||
            lines.Any(line => line is not { Quantity: > 0 and <= CallLimits.MaxOrderQuantity } ||
                !Quantities.IsPrecise(line.Quantity)) ||
            lines.DistinctBy(line => line.ProductId).Count() != lines.Length)
            return Problem(nameof(request.Lines), "Send each product that was despatched once, with how much.");

        RecordDespatchResult result = await store.RecordAsync(
            orderId,
            user.FindFirstValue("sub")!,
            new NewDespatch(request.SubmissionId, request.Revision, request.DespatchedOn, lines),
            cancellationToken);
        return result.Status switch
        {
            RecordDespatchStatus.Done => Results.Ok(new RecordedDespatch(result.Despatched)),
            RecordDespatchStatus.NotFound => Results.NotFound(),
            RecordDespatchStatus.OrderChanged => Results.Conflict(),
            RecordDespatchStatus.InvalidDate => Problem(
                nameof(request.DespatchedOn), "Give a day from when the order was accepted until today."),
            RecordDespatchStatus.NotWhole => Problem(
                nameof(request.Lines), "Give a whole number of each product that is sold as Each."),
            _ => Results.ValidationProblem(result.Outstanding.ToDictionary(
                product => product.Key.ToString(), product => new[]
                {
                    string.Create(CultureInfo.InvariantCulture, $"Only {product.Value:0.###} outstanding")
                }))
        };
    }

    private static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

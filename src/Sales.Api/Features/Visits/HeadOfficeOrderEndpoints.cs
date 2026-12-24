namespace Sales.Api.Features.Visits;

/// <summary>
///     The endpoints Head Office uses to look at submitted orders. There is none that accepts one, because the
///     order cut-off does that.
/// </summary>
internal static class HeadOfficeOrderEndpoints
{
    public static void MapHeadOfficeOrderEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder orders = headOffice.MapGroup("/orders");
        orders.MapGet("/", ListAsync);
        orders.MapGet("/{orderId:int}", FindAsync);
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
}

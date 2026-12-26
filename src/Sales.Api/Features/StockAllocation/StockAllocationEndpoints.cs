using System.Security.Claims;

namespace Sales.Api.Features.StockAllocation;

internal static class StockAllocationEndpoints
{
    private sealed record SetOnHandRequest(decimal? OnHand);

    private sealed record ShortProductQueue(int Count, IReadOnlyList<ShortProductSummary> Items);

    public static IServiceCollection AddStockAllocationFeature(this IServiceCollection services)
    {
        services.AddScoped<StockAllocationStore>();
        return services;
    }

    public static void MapStockAllocationEndpoints(this RouteGroupBuilder headOffice)
    {
        RouteGroupBuilder stock = headOffice.MapGroup("/products/{productId:guid}/stock");
        stock.MapGet("/", FindStockAsync);
        stock.MapPut("/", SetOnHandAsync);
        headOffice.MapGet("/stock-allocation/short-products", ListShortProductsAsync);
    }

    private static async Task<IResult> ListShortProductsAsync(
        StockAllocationStore store, CancellationToken cancellationToken)
    {
        IReadOnlyList<ShortProductSummary> items = await store.ReadShortProductsAsync(cancellationToken);
        return Results.Ok(new ShortProductQueue(items.Count, items));
    }

    private static async Task<IResult> FindStockAsync(
        Guid productId, StockAllocationStore store, CancellationToken cancellationToken) =>
        await store.FindStockAsync(productId, cancellationToken) is { } state
            ? Results.Ok(state)
            : Results.NotFound();

    private static async Task<IResult> SetOnHandAsync(
        Guid productId,
        SetOnHandRequest request,
        ClaimsPrincipal user,
        StockAllocationStore store,
        CancellationToken cancellationToken)
    {
        if (request.OnHand is not { } onHand || onHand < 0m || onHand > StockLimits.MaxOnHand ||
            !Quantities.IsPrecise(onHand))
            return Problem(
                nameof(SetOnHandRequest.OnHand),
                $"Enter a quantity from 0 to {StockLimits.MaxOnHand:0} with up to {Quantities.MaxDecimals} decimal places.");

        SetOnHandResult result = await store.SetOnHandAsync(
            productId, onHand, user.FindFirstValue("sub")!, cancellationToken);
        return result.Status switch
        {
            SetOnHandStatus.Saved => Results.Ok(result.Stock),
            SetOnHandStatus.NotFound => Results.NotFound(),
            _ => Problem(nameof(SetOnHandRequest.OnHand), "Enter a whole number for a product sold as Each.")
        };
    }

    private static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

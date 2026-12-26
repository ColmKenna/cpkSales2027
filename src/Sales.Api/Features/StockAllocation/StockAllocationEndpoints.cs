using System.Security.Claims;

namespace Sales.Api.Features.StockAllocation;

internal static class StockAllocationEndpoints
{
    private sealed record SetOnHandRequest(decimal? OnHand);

    private sealed record AddIncomingRequest(decimal? Quantity, DateOnly? ExpectedOn, string? Note);

    private sealed record RemovedIncoming(int Id);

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
        stock.MapPost("/incoming", AddIncomingAsync);
        stock.MapDelete("/incoming/{incomingId:int}", RemoveIncomingAsync);
        headOffice.MapGet("/stock-allocation/short-products", ListShortProductsAsync);
        headOffice.MapGet("/stock-allocation/products/{productId:guid}", GetAllocationViewAsync);
    }

    private static async Task<IResult> GetAllocationViewAsync(
        Guid productId, int[]? includeIncoming, StockAllocationStore store, CancellationToken cancellationToken) =>
        await store.ReadAllocationViewAsync(productId, includeIncoming, cancellationToken) is { } view
            ? Results.Ok(view)
            : Results.NotFound();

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

    private static async Task<IResult> AddIncomingAsync(
        Guid productId,
        AddIncomingRequest request,
        ClaimsPrincipal user,
        StockAllocationStore store,
        CancellationToken cancellationToken)
    {
        if (request.Quantity is not { } quantity || quantity <= 0m || quantity > StockLimits.MaxIncomingQuantity ||
            !Quantities.IsPrecise(quantity))
            return Problem(
                nameof(AddIncomingRequest.Quantity),
                $"Enter a quantity above 0 up to {StockLimits.MaxIncomingQuantity:0} with up to {Quantities.MaxDecimals} decimal places.");

        if (request.ExpectedOn is not { } expectedOn)
            return Problem(nameof(AddIncomingRequest.ExpectedOn), "Choose the expected arrival date.");

        if (request.Note is not null && request.Note.Trim().Length > StockLimits.MaxIncomingNoteLength)
            return Problem(
                nameof(AddIncomingRequest.Note),
                $"Enter a note of up to {StockLimits.MaxIncomingNoteLength} characters.");

        AddIncomingResult result = await store.AddIncomingAsync(
            productId, quantity, expectedOn, request.Note, user.FindFirstValue("sub")!, cancellationToken);
        return result.Status switch
        {
            AddIncomingStatus.Saved => Results.Ok(result.Delivery),
            AddIncomingStatus.NotFound => Results.NotFound(),
            _ => Problem(nameof(AddIncomingRequest.Quantity), "Enter a whole number for a product sold as Each.")
        };
    }

    private static async Task<IResult> RemoveIncomingAsync(
        Guid productId, int incomingId, StockAllocationStore store, CancellationToken cancellationToken) =>
        await store.RemoveIncomingAsync(productId, incomingId, cancellationToken)
            ? Results.Ok(new RemovedIncoming(incomingId))
            : Results.NotFound();

    private static IResult Problem(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

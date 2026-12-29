using System.Security.Claims;

namespace Sales.Api.Features.StockAllocation;

internal static class StockAllocationEndpoints
{
    private sealed record SetOnHandRequest(decimal? OnHand);

    private sealed record AddIncomingRequest(decimal? Quantity, DateOnly? ExpectedOn, string? Note);

    private sealed record RemovedIncoming(int Id);

    private sealed record ShortProductQueue(int Count, IReadOnlyList<ShortProductSummary> Items);

    private sealed record PreviewReleaseRequest(
        ReleaseAllocationEntry[]? Entries, int[]? IncludeIncomingIds, int? SingleOrderId);

    private sealed record ConfirmReleaseRequest(
        Guid SubmissionId, ReleaseAllocationEntry[]? Entries, int[]? IncludeIncomingIds, int? SingleOrderId);

    private sealed record ReleaseOutcome(
        bool Released, int? ReleaseId, decimal TotalReleased, ReleaseAllocationPreview? Preview);

    private sealed record SaveDraftRequest(ReleaseAllocationEntry[]? Entries, int[]? IncludeIncomingIds);

    private sealed record DiscardedAllocationDraft(Guid ProductId);

    public static IServiceCollection AddStockAllocationFeature(this IServiceCollection services)
    {
        services.AddScoped<ProductStockStore>();
        services.AddScoped<StockShortfallQueryService>();
        services.AddScoped<AllocationViewService>();
        services.AddScoped<AllocationDraftStore>();
        services.AddScoped<AllocationReleaseStore>();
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
        headOffice.MapPost("/stock-allocation/products/{productId:guid}/releases/preview", PreviewReleaseAsync);
        headOffice.MapPost("/stock-allocation/products/{productId:guid}/releases", ConfirmReleaseAsync);
        headOffice.MapPut("/stock-allocation/products/{productId:guid}/draft", SaveDraftAsync);
        headOffice.MapDelete("/stock-allocation/products/{productId:guid}/draft", DiscardDraftAsync);
    }

    private static async Task<IResult> PreviewReleaseAsync(
        Guid productId,
        PreviewReleaseRequest request,
        AllocationReleaseStore store,
        CancellationToken cancellationToken)
    {
        if (request.Entries is { } entries &&
            entries.Any(e => e.Quantity < 0m || e.Quantity > StockLimits.MaxOnHand || !Quantities.IsPrecise(e.Quantity)))
            return ValidationProblems.SingleField(nameof(PreviewReleaseRequest.Entries),
                $"Each quantity must be between 0 and {StockLimits.MaxOnHand:0} with up to {Quantities.MaxDecimals} decimal places.");

        return await store.PreviewReleaseAsync(
                productId,
                request.Entries ?? [],
                request.IncludeIncomingIds,
                request.SingleOrderId,
                cancellationToken) is { } preview
            ? Results.Ok(preview)
            : Results.NotFound();
    }

    private static async Task<IResult> ConfirmReleaseAsync(
        Guid productId,
        ConfirmReleaseRequest request,
        ClaimsPrincipal user,
        AllocationReleaseStore store,
        CancellationToken cancellationToken)
    {
        if (request.SubmissionId == Guid.Empty)
            return ValidationProblems.SingleField(
                nameof(ConfirmReleaseRequest.SubmissionId), "Give the release a submission id.");

        if (request.Entries is { } entries &&
            entries.Any(e => e.Quantity < 0m || e.Quantity > StockLimits.MaxOnHand || !Quantities.IsPrecise(e.Quantity)))
            return ValidationProblems.SingleField(nameof(ConfirmReleaseRequest.Entries),
                $"Each quantity must be between 0 and {StockLimits.MaxOnHand:0} with up to {Quantities.MaxDecimals} decimal places.");

        ReleaseAllocationResult result = await store.ReleaseAsync(
            productId,
            request.SubmissionId,
            user.FindFirstValue("sub")!,
            request.Entries ?? [],
            request.IncludeIncomingIds,
            request.SingleOrderId,
            cancellationToken);
        return result.Status switch
        {
            ReleaseAllocationStatus.Released => Results.Ok(
                new ReleaseOutcome(true, result.ReleaseId, result.TotalReleased, result.Preview)),
            ReleaseAllocationStatus.Blocked => Results.Ok(
                new ReleaseOutcome(false, null, 0m, result.Preview)),
            ReleaseAllocationStatus.NotFound => Results.NotFound(),
            _ => ValidationProblems.SingleField(
                nameof(ConfirmReleaseRequest.Entries), "Enter a whole number for a product sold as Each.")
        };
    }

    private static async Task<IResult> GetAllocationViewAsync(
        Guid productId,
        int[]? includeIncoming,
        bool? ignoreDraft,
        AllocationViewService store,
        CancellationToken cancellationToken) =>
        await store.ReadAllocationViewAsync(productId, includeIncoming, ignoreDraft == true, cancellationToken) is { } view
            ? Results.Ok(view)
            : Results.NotFound();

    private static async Task<IResult> SaveDraftAsync(
        Guid productId,
        SaveDraftRequest request,
        ClaimsPrincipal user,
        AllocationDraftStore store,
        CancellationToken cancellationToken)
    {
        if (request.Entries is { } entries &&
            entries.Any(e => e.Quantity < 0m || e.Quantity > StockLimits.MaxOnHand || !Quantities.IsPrecise(e.Quantity)))
            return ValidationProblems.SingleField(nameof(SaveDraftRequest.Entries),
                $"Each quantity must be between 0 and {StockLimits.MaxOnHand:0} with up to {Quantities.MaxDecimals} decimal places.");

        SaveDraftResult result = await store.SaveDraftAsync(
            productId,
            user.FindFirstValue("sub")!,
            request.Entries ?? [],
            request.IncludeIncomingIds,
            cancellationToken);
        return result.Status switch
        {
            SaveDraftStatus.Saved => Results.Ok(result.Draft),
            SaveDraftStatus.NotFound => Results.NotFound(),
            _ => ValidationProblems.SingleField(
                nameof(SaveDraftRequest.Entries), result.ErrorMessage ?? "Invalid draft quantities.")
        };
    }

    private static async Task<IResult> DiscardDraftAsync(
        Guid productId, AllocationDraftStore store, CancellationToken cancellationToken) =>
        await store.DiscardDraftAsync(productId, cancellationToken)
            ? Results.Ok(new DiscardedAllocationDraft(productId))
            : Results.NotFound();

    private static async Task<IResult> ListShortProductsAsync(
        StockShortfallQueryService store, CancellationToken cancellationToken)
    {
        IReadOnlyList<ShortProductSummary> items = await store.ReadShortProductsAsync(cancellationToken);
        return Results.Ok(new ShortProductQueue(items.Count, items));
    }

    private static async Task<IResult> FindStockAsync(
        Guid productId, ProductStockStore store, CancellationToken cancellationToken) =>
        await store.FindStockAsync(productId, cancellationToken) is { } state
            ? Results.Ok(state)
            : Results.NotFound();

    private static async Task<IResult> SetOnHandAsync(
        Guid productId,
        SetOnHandRequest request,
        ClaimsPrincipal user,
        ProductStockStore store,
        CancellationToken cancellationToken)
    {
        if (request.OnHand is not { } onHand || onHand < 0m || onHand > StockLimits.MaxOnHand ||
            !Quantities.IsPrecise(onHand))
            return ValidationProblems.SingleField(
                nameof(SetOnHandRequest.OnHand),
                $"Enter a quantity from 0 to {StockLimits.MaxOnHand:0} with up to {Quantities.MaxDecimals} decimal places.");

        SetOnHandResult result = await store.SetOnHandAsync(
            productId, onHand, user.FindFirstValue("sub")!, cancellationToken);
        return result.Status switch
        {
            SetOnHandStatus.Saved => Results.Ok(result.Stock),
            SetOnHandStatus.NotFound => Results.NotFound(),
            _ => ValidationProblems.SingleField(
                nameof(SetOnHandRequest.OnHand), "Enter a whole number for a product sold as Each.")
        };
    }

    private static async Task<IResult> AddIncomingAsync(
        Guid productId,
        AddIncomingRequest request,
        ClaimsPrincipal user,
        ProductStockStore store,
        CancellationToken cancellationToken)
    {
        if (request.Quantity is not { } quantity || quantity <= 0m || quantity > StockLimits.MaxIncomingQuantity ||
            !Quantities.IsPrecise(quantity))
            return ValidationProblems.SingleField(
                nameof(AddIncomingRequest.Quantity),
                $"Enter a quantity above 0 up to {StockLimits.MaxIncomingQuantity:0} with up to {Quantities.MaxDecimals} decimal places.");

        if (request.ExpectedOn is not { } expectedOn)
            return ValidationProblems.SingleField(nameof(AddIncomingRequest.ExpectedOn), "Choose the expected arrival date.");

        if (request.Note is not null && request.Note.Trim().Length > StockLimits.MaxIncomingNoteLength)
            return ValidationProblems.SingleField(
                nameof(AddIncomingRequest.Note),
                $"Enter a note of up to {StockLimits.MaxIncomingNoteLength} characters.");

        AddIncomingResult result = await store.AddIncomingAsync(
            productId, quantity, expectedOn, request.Note, user.FindFirstValue("sub")!, cancellationToken);
        return result.Status switch
        {
            AddIncomingStatus.Saved => Results.Ok(result.Delivery),
            AddIncomingStatus.NotFound => Results.NotFound(),
            _ => ValidationProblems.SingleField(
                nameof(AddIncomingRequest.Quantity), "Enter a whole number for a product sold as Each.")
        };
    }

    private static async Task<IResult> RemoveIncomingAsync(
        Guid productId, int incomingId, ProductStockStore store, CancellationToken cancellationToken) =>
        await store.RemoveIncomingAsync(productId, incomingId, cancellationToken)
            ? Results.Ok(new RemovedIncoming(incomingId))
            : Results.NotFound();
}

using System.Globalization;

namespace Sales.Web.Services;

public sealed class HeadOfficeStockAllocationClient(
    HttpClient httpClient, ILogger<HeadOfficeStockAllocationClient> logger)
{
    private const string BasePath = "/api/v1/staff/head-office/stock-allocation";
    private const string ProductsPath = "/api/v1/staff/head-office/products";

    private readonly SalesApiSender _sender = new(httpClient, logger);

    internal Task<ApiCallResult<ShortProductQueueDto>> GetShortProductsAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<ShortProductQueueDto>($"{BasePath}/short-products", cancellationToken);

    internal Task<ApiCallResult<AllocationViewDto>> GetAllocationViewAsync(
        Guid productId,
        IReadOnlyCollection<int>? includeIncomingIds,
        CancellationToken cancellationToken,
        bool ignoreDraft = false)
    {
        string path = $"{BasePath}/products/{productId}";
        List<string> queryParts = [];
        if (includeIncomingIds is { Count: > 0 })
            queryParts.AddRange(includeIncomingIds
                .Distinct()
                .Select(id => string.Create(CultureInfo.InvariantCulture, $"includeIncoming={id}")));
        if (ignoreDraft)
            queryParts.Add("ignoreDraft=true");
        if (queryParts.Count > 0)
            path = $"{path}?{string.Join("&", queryParts)}";

        return _sender.GetAsync<AllocationViewDto>(path, cancellationToken);
    }

    internal Task<ApiCallResult<ProductStockStateDto>> GetProductStockAsync(
        Guid productId, CancellationToken cancellationToken) =>
        _sender.GetAsync<ProductStockStateDto>(StockPath(productId), cancellationToken);

    internal Task<ApiCallResult<ProductStockStateDto>> SetOnHandAsync(
        Guid productId, decimal onHand, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ProductStockStateDto>(StockPath(productId), new { onHand }, cancellationToken);

    internal Task<ApiCallResult<IncomingDeliveryDto>> AddIncomingAsync(
        Guid productId, decimal quantity, DateOnly expectedOn, string? note, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<IncomingDeliveryDto>(
            $"{StockPath(productId)}/incoming",
            new { quantity, expectedOn, note },
            cancellationToken);

    internal Task<ApiCallResult<RemovedIncomingDto>> RemoveIncomingAsync(
        Guid productId, int incomingId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<RemovedIncomingDto>(
            string.Create(CultureInfo.InvariantCulture, $"{StockPath(productId)}/incoming/{incomingId}"),
            cancellationToken);

    internal Task<ApiCallResult<ReleaseAllocationPreviewDto>> PreviewReleaseAsync(
        Guid productId,
        IReadOnlyList<ReleaseAllocationEntryDto> entries,
        IReadOnlyCollection<int>? includeIncomingIds,
        int? singleOrderId,
        CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<ReleaseAllocationPreviewDto>(
            $"{BasePath}/products/{productId}/releases/preview",
            new { entries, includeIncomingIds, singleOrderId },
            cancellationToken);

    internal Task<ApiCallResult<ReleaseOutcomeDto>> ConfirmReleaseAsync(
        Guid productId,
        Guid submissionId,
        IReadOnlyList<ReleaseAllocationEntryDto> entries,
        IReadOnlyCollection<int>? includeIncomingIds,
        int? singleOrderId,
        CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<ReleaseOutcomeDto>(
            $"{BasePath}/products/{productId}/releases",
            new { submissionId, entries, includeIncomingIds, singleOrderId },
            cancellationToken);

    internal Task<ApiCallResult<SavedAllocationDraftDto>> SaveDraftAsync(
        Guid productId,
        IReadOnlyList<ReleaseAllocationEntryDto> entries,
        IReadOnlyCollection<int>? includeIncomingIds,
        CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<SavedAllocationDraftDto>(
            $"{BasePath}/products/{productId}/draft",
            new { entries, includeIncomingIds },
            cancellationToken);

    internal Task<ApiCallResult<DiscardedAllocationDraftDto>> DiscardDraftAsync(
        Guid productId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<DiscardedAllocationDraftDto>(
            $"{BasePath}/products/{productId}/draft",
            cancellationToken);

    private static string StockPath(Guid productId) => $"{ProductsPath}/{productId}/stock";
}

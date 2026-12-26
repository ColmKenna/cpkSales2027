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
        Guid productId, IReadOnlyCollection<int>? includeIncomingIds, CancellationToken cancellationToken)
    {
        string path = $"{BasePath}/products/{productId}";
        if (includeIncomingIds is { Count: > 0 })
        {
            string query = string.Join("&", includeIncomingIds
                .Distinct()
                .Select(id => string.Create(CultureInfo.InvariantCulture, $"includeIncoming={id}")));
            path = $"{path}?{query}";
        }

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

    private static string StockPath(Guid productId) => $"{ProductsPath}/{productId}/stock";
}

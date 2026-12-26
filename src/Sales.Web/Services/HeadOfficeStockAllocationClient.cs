namespace Sales.Web.Services;

public sealed class HeadOfficeStockAllocationClient(
    HttpClient httpClient, ILogger<HeadOfficeStockAllocationClient> logger)
{
    private const string BasePath = "/api/v1/staff/head-office/stock-allocation";

    private readonly SalesApiSender _sender = new(httpClient, logger);

    internal Task<ApiCallResult<ShortProductQueueDto>> GetShortProductsAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<ShortProductQueueDto>($"{BasePath}/short-products", cancellationToken);
}

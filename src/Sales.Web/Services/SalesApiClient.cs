namespace Sales.Web.Services;

public sealed class SalesPublicApiClient(
    HttpClient httpClient, ILogger<SalesPublicApiClient> logger, ApiInfoCache apiInfoCache)
{
    public const int DefaultCatalogPageLimit = 50;
    public const string NextCursorHeaderName = SalesApiSender.NextCursorHeaderName;

    private readonly SalesApiSender _sender = new(httpClient, logger);

    public Task<ApiCallResult<CatalogPageDto>> GetCatalogPageAsync(
        int limit = DefaultCatalogPageLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        _sender.GetCursorPageAsync<PublicCatalogItemDto, CatalogPageDto>(
            "/api/v1/catalog/items",
            "Catalog API",
            limit,
            cursor,
            static (items, nextCursor) => new CatalogPageDto(items, nextCursor),
            cancellationToken);

    public Task<ApiInfoDto?> GetApiInfoAsync(CancellationToken cancellationToken) =>
        apiInfoCache.GetOrFetchAsync(FetchApiInfoAsync, cancellationToken);

    // Takes no cancellation token, because one visitor leaving must not end the request for the others.
    private async Task<ApiInfoDto?> FetchApiInfoAsync()
    {
        ApiCallResult<ApiInfoDto> result = await _sender.GetAsync<ApiInfoDto>("/api/v1/info", CancellationToken.None);
        return result.Value;
    }
}

public sealed class SalesAuthorizedApiClient(HttpClient httpClient, ILogger<SalesAuthorizedApiClient> logger)
{
    public const int DefaultOrdersPageLimit = 50;
    public const string NextCursorHeaderName = SalesApiSender.NextCursorHeaderName;

    private readonly SalesApiSender _sender = new(httpClient, logger);

    public Task<ApiCallResult<IReadOnlyList<OrderDto>>> GetOrdersAsync(CancellationToken cancellationToken) =>
        GetOrdersAsync(DefaultOrdersPageLimit, cursor: null, cancellationToken);

    public async Task<ApiCallResult<IReadOnlyList<OrderDto>>> GetOrdersAsync(
        int limit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        SalesApiSender.UnwrapItems(
            await GetOrdersPageAsync(limit, cursor, cancellationToken),
            static page => page.Items);

    public Task<ApiCallResult<OrderPageDto>> GetOrdersPageAsync(
        int limit = DefaultOrdersPageLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        _sender.GetCursorPageAsync<OrderDto, OrderPageDto>(
            "/api/v1/orders",
            "Orders API",
            limit,
            cursor,
            static (items, nextCursor) => new OrderPageDto(items, nextCursor),
            cancellationToken);

    public Task<ApiCallResult<OrderDto>> CreateOrderAsync(CreateOrderDto request, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<OrderDto>(
            "/api/v1/orders",
            request,
            cancellationToken,
            static status => $"Could not place order (HTTP {(int)status}).",
            "Sales.Api returned an empty order response.");

    internal Task<ApiCallResult<string[]>> GetStaffRolesAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<string[]>("/api/v1/staff/access", cancellationToken);
}

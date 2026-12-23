using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;

namespace Sales.Web.Services;

public sealed record CatalogItemDto(Guid Id, string Sku, string Name, decimal UnitPrice);

public sealed record OrderDto(
    Guid Id,
    string CustomerSubjectId,
    Guid CatalogItemId,
    string ItemName,
    int Quantity,
    decimal UnitPrice,
    decimal TotalPrice,
    DateTimeOffset CreatedAtUtc);

public sealed record CreateOrderDto(Guid CatalogItemId, int Quantity);

public sealed record ApiInfoDto(string Service, string Architecture, string[] Modules, DateTimeOffset ServerTimeUtc);

public sealed record CatalogPageDto(IReadOnlyList<CatalogItemDto> Items, string? NextCursor);

public sealed record OrderPageDto(IReadOnlyList<OrderDto> Items, string? NextCursor);

public sealed record ApiCallResult<T>(bool Succeeded, T? Value, string? ErrorMessage)
{
    internal HttpStatusCode? StatusCode { get; init; }

    /// <summary>The caller's current staff roles, when a role-protected endpoint reported them.</summary>
    internal string[]? StaffRoles { get; init; }
}

public sealed record PlaceDto(int Id, string Name);
public sealed record GeographyDto(PlaceDto? Region, PlaceDto? County, PlaceDto[] Items, string? Next);

public sealed class SalesPublicApiClient(
    HttpClient httpClient, ILogger<SalesPublicApiClient> logger, IMemoryCache? memoryCache = null)
{
    public const int DefaultCatalogPageLimit = 50;
    public const string NextCursorHeaderName = SalesApiSender.NextCursorHeaderName;
    public static readonly TimeSpan ApiInfoCacheDuration = TimeSpan.FromMinutes(5);

    private readonly SalesApiSender _sender = new(httpClient, logger);
    private static readonly object ApiInfoCacheKey = new();
    private static readonly ConditionalWeakTable<IMemoryCache, SharedApiInfoRequest> ApiInfoRequests = new();

    public Task<ApiCallResult<CatalogPageDto>> GetCatalogPageAsync(
        int limit = DefaultCatalogPageLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        _sender.GetCursorPageAsync<CatalogItemDto, CatalogPageDto>(
            "/api/v1/catalog/items",
            "Catalog API",
            limit,
            cursor,
            static (items, nextCursor) => new CatalogPageDto(items, nextCursor),
            cancellationToken);

    public async Task<ApiInfoDto?> GetApiInfoAsync(CancellationToken cancellationToken)
    {
        if (memoryCache is null)
            return await FetchApiInfoAsync(cancellationToken);

        if (memoryCache.TryGetValue(ApiInfoCacheKey, out ApiInfoDto? cached) && cached is not null)
            return cached;

        // Callers that arrive while a request is running wait for that one, whether it succeeds or fails.
        SharedApiInfoRequest shared = ApiInfoRequests.GetOrCreateValue(memoryCache);
        Task<ApiInfoDto?> request;
        lock (shared)
        {
            if (memoryCache.TryGetValue(ApiInfoCacheKey, out cached) && cached is not null)
                return cached;

            if (shared.Running is not { IsCompleted: false })
                shared.Running = FetchAndCacheApiInfoAsync(memoryCache);
            request = shared.Running;
        }

        return await request.WaitAsync(cancellationToken);
    }

    // Takes no cancellation token, because one visitor leaving must not end the request for the others.
    private async Task<ApiInfoDto?> FetchAndCacheApiInfoAsync(IMemoryCache cache)
    {
        ApiInfoDto? info = await FetchApiInfoAsync(CancellationToken.None);
        if (info is not null)
            cache.Set(ApiInfoCacheKey, info, ApiInfoCacheDuration);

        return info;
    }

    private async Task<ApiInfoDto?> FetchApiInfoAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<ApiInfoDto> result = await _sender.SendForValueAsync<ApiInfoDto>(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/info"), cancellationToken);
        return result.Value;
    }

    private sealed class SharedApiInfoRequest
    {
        public Task<ApiInfoDto?>? Running { get; set; }
    }
}

public sealed class SalesAuthorizedApiClient(HttpClient httpClient, ILogger<SalesAuthorizedApiClient> logger)
{
    private const string GeographyPath = "/api/v1/staff/head-office/geography";
    public const int DefaultOrdersPageLimit = 50;
    public const string NextCursorHeaderName = SalesApiSender.NextCursorHeaderName;

    private readonly SalesApiSender _sender = new(httpClient, logger);

    internal Task<ApiCallResult<string[]>> GetStaffRolesAsync(CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<string[]>(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/staff/access"), cancellationToken);

    internal Task<ApiCallResult<GeographyDto>> GetGeographyAsync(
        int? regionId, int? countyId, string? after, CancellationToken cancellationToken)
    {
        string path = QueryHelpers.AddQueryString(GeographyPath, new Dictionary<string, string?>
        {
            ["regionId"] = regionId?.ToString(CultureInfo.InvariantCulture),
            ["countyId"] = countyId?.ToString(CultureInfo.InvariantCulture),
            ["after"] = after
        });
        return _sender.SendForValueAsync<GeographyDto>(
            new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);
    }

    internal Task<ApiCallResult<PlaceDto>> AddPlaceAsync(
        string name, int? regionId, int? countyId, CancellationToken cancellationToken)
    {
        GeographyLevel level = GeographyLevel.Under(regionId, countyId)
            ?? throw new ArgumentException("A county needs its region.", nameof(countyId));
        return _sender.SendForValueAsync<PlaceDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{GeographyPath}/{level.RouteSegment}")
            {
                Content = JsonContent.Create(new { name, regionId, countyId })
            },
            cancellationToken);
    }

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
        _sender.SendForValueAsync<OrderDto>(
            new HttpRequestMessage(HttpMethod.Post, "/api/v1/orders") { Content = JsonContent.Create(request) },
            cancellationToken,
            static status => $"Could not place order (HTTP {(int)status}).",
            "Sales.Api returned an empty order response.");
}

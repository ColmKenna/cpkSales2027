using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Polly;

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

public sealed class SalesPublicApiClient(HttpClient httpClient, IMemoryCache? memoryCache = null)
{
    public const int DefaultCatalogPageLimit = 50;
    public const string NextCursorHeaderName = SalesApiClientHelper.NextCursorHeaderName;
    public static readonly TimeSpan ApiInfoCacheDuration = TimeSpan.FromMinutes(5);

    private static readonly object ApiInfoCacheKey = new();
    private static readonly ConditionalWeakTable<IMemoryCache, SharedApiInfoRequest> ApiInfoRequests = new();

    public Task<ApiCallResult<CatalogPageDto>> GetCatalogPageAsync(
        int limit = DefaultCatalogPageLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        SalesApiClientHelper.GetCursorPageAsync<CatalogItemDto, CatalogPageDto>(
            httpClient,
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
        ApiCallResult<ApiInfoDto> result = await SalesApiClientHelper.SendForValueAsync<ApiInfoDto>(
            httpClient, new HttpRequestMessage(HttpMethod.Get, "/api/v1/info"), cancellationToken);
        return result.Value;
    }

    private sealed class SharedApiInfoRequest
    {
        public Task<ApiInfoDto?>? Running { get; set; }
    }
}

public sealed class SalesAuthorizedApiClient(HttpClient httpClient)
{
    private const string GeographyPath = "/api/v1/staff/head-office/geography";
    public const int DefaultOrdersPageLimit = 50;
    public const string NextCursorHeaderName = SalesApiClientHelper.NextCursorHeaderName;

    internal Task<ApiCallResult<string[]>> GetStaffRolesAsync(CancellationToken cancellationToken) =>
        SalesApiClientHelper.SendForValueAsync<string[]>(
            httpClient, new HttpRequestMessage(HttpMethod.Get, "/api/v1/staff/access"), cancellationToken);

    internal Task<ApiCallResult<GeographyDto>> GetGeographyAsync(
        int? regionId, int? countyId, string? after, CancellationToken cancellationToken)
    {
        string path = QueryHelpers.AddQueryString(GeographyPath, new Dictionary<string, string?>
        {
            ["regionId"] = regionId?.ToString(CultureInfo.InvariantCulture),
            ["countyId"] = countyId?.ToString(CultureInfo.InvariantCulture),
            ["after"] = after
        });
        return SalesApiClientHelper.SendForValueAsync<GeographyDto>(
            httpClient, new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);
    }

    internal Task<ApiCallResult<PlaceDto>> AddPlaceAsync(
        string name, int? regionId, int? countyId, CancellationToken cancellationToken)
    {
        GeographyLevel level = GeographyLevel.Under(regionId, countyId)
            ?? throw new ArgumentException("A county needs its region.", nameof(countyId));
        return SalesApiClientHelper.SendForValueAsync<PlaceDto>(
            httpClient,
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
        SalesApiClientHelper.UnwrapItems(
            await GetOrdersPageAsync(limit, cursor, cancellationToken),
            static page => page.Items);

    public Task<ApiCallResult<OrderPageDto>> GetOrdersPageAsync(
        int limit = DefaultOrdersPageLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        SalesApiClientHelper.GetCursorPageAsync<OrderDto, OrderPageDto>(
            httpClient,
            "/api/v1/orders",
            "Orders API",
            limit,
            cursor,
            static (items, nextCursor) => new OrderPageDto(items, nextCursor),
            cancellationToken);

    public Task<ApiCallResult<OrderDto>> CreateOrderAsync(CreateOrderDto request, CancellationToken cancellationToken) =>
        SalesApiClientHelper.SendForValueAsync<OrderDto>(
            httpClient,
            new HttpRequestMessage(HttpMethod.Post, "/api/v1/orders") { Content = JsonContent.Create(request) },
            cancellationToken,
            static status => $"Could not place order (HTTP {(int)status}).",
            "Sales.Api returned an empty order response.");
}

file static class SalesApiClientHelper
{
    public const string NextCursorHeaderName = "X-Next-Cursor";
    private const string UnreachableErrorMessage = "Sales.Api is currently unreachable.";
    private const string TimeoutErrorMessage = "Timed out contacting Sales.Api.";

    public static ApiCallResult<IReadOnlyList<TItem>> UnwrapItems<TItem, TPage>(
        ApiCallResult<TPage> pageResult,
        Func<TPage, IReadOnlyList<TItem>> getItems) =>
        new(
            pageResult.Succeeded,
            pageResult.Value is null ? [] : getItems(pageResult.Value) ?? [],
            pageResult.ErrorMessage);

    public static Task<ApiCallResult<TPage>> GetCursorPageAsync<TItem, TPage>(
        HttpClient httpClient,
        string endpointPath,
        string apiLabel,
        int limit,
        string? cursor,
        Func<IReadOnlyList<TItem>, string?, TPage> createPage,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        string requestUri = QueryHelpers.AddQueryString(endpointPath, new Dictionary<string, string?>
        {
            ["limit"] = limit.ToString(CultureInfo.InvariantCulture),
            ["cursor"] = string.IsNullOrEmpty(cursor) ? null : cursor
        });

        TPage emptyPage = createPage([], null);

        return SendAsync(
            httpClient,
            new HttpRequestMessage(HttpMethod.Get, requestUri),
            async response =>
            {
                List<TItem>? items = await response.Content.ReadFromJsonAsync<List<TItem>>(cancellationToken);
                string? nextCursor = response.Headers.TryGetValues(NextCursorHeaderName, out IEnumerable<string>? values)
                    ? values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))
                    : null;

                return new ApiCallResult<TPage>(true, createPage(items ?? [], nextCursor), null);
            },
            status => $"{apiLabel} returned HTTP {(int)status}.",
            emptyPage,
            cancellationToken);
    }

    /// <summary>
    ///     Sends a request whose successful response is one JSON value. A missing value is a failure.
    /// </summary>
    public static Task<ApiCallResult<T>> SendForValueAsync<T>(
        HttpClient httpClient,
        HttpRequestMessage request,
        CancellationToken cancellationToken,
        Func<HttpStatusCode, string>? describeFailure = null,
        string emptyResponseMessage = "Sales.Api returned an empty response.")
        where T : class =>
        SendAsync(
            httpClient,
            request,
            async response => await response.Content.ReadFromJsonAsync<T>(cancellationToken) is { } value
                ? new ApiCallResult<T>(true, value, null)
                : new ApiCallResult<T>(false, null, emptyResponseMessage),
            describeFailure ?? (static status => $"Sales.Api returned HTTP {(int)status}."),
            fallbackValue: null,
            cancellationToken);

    /// <summary>
    ///     The one place that sends a request to Sales.Api and turns refusals, outages and timeouts into a
    ///     failed result. The caller's own cancellation is still thrown.
    /// </summary>
    private static async Task<ApiCallResult<T>> SendAsync<T>(
        HttpClient httpClient,
        HttpRequestMessage request,
        Func<HttpResponseMessage, Task<ApiCallResult<T>>> readSuccessAsync,
        Func<HttpStatusCode, string> describeFailure,
        T? fallbackValue,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage ownedRequest = request;
        try
        {
            using HttpResponseMessage response = await httpClient.SendAsync(ownedRequest, cancellationToken);
            ApiCallResult<T> result = response.IsSuccessStatusCode
                ? await readSuccessAsync(response)
                : new ApiCallResult<T>(false, fallbackValue, describeFailure(response.StatusCode))
                {
                    StatusCode = response.StatusCode
                };
            return result with { StaffRoles = ReadStaffRoles(response) };
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or ExecutionRejectedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new ApiCallResult<T>(false, fallbackValue, UnreachableErrorMessage);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiCallResult<T>(false, fallbackValue, TimeoutErrorMessage);
        }
    }

    private static string[]? ReadStaffRoles(HttpResponseMessage response) =>
        response.Headers.TryGetValues(StaffRoles.HeaderName, out IEnumerable<string>? values)
            ? values.SelectMany(value => value.Split(
                ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToArray()
            : null;
}

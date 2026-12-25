using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Polly;

namespace Sales.Web.Services;

/// <summary>
///     Sends the requests of the Sales.Api clients. The caller always gets a result to show, so what went
///     wrong is logged here.
/// </summary>
internal sealed class SalesApiSender(HttpClient httpClient, ILogger logger)
{
    public const string NextCursorHeaderName = "X-Next-Cursor";
    private const string UnreachableErrorMessage = "Sales.Api is currently unreachable.";
    private const string UnreadableErrorMessage = "Sales.Api sent a response that could not be read.";
    private const string TimeoutErrorMessage = "Timed out contacting Sales.Api.";

    public static ApiCallResult<IReadOnlyList<TItem>> UnwrapItems<TItem, TPage>(
        ApiCallResult<TPage> pageResult,
        Func<TPage, IReadOnlyList<TItem>> getItems) =>
        new(
            pageResult.Succeeded,
            pageResult.Value is null ? [] : getItems(pageResult.Value) ?? [],
            pageResult.ErrorMessage);

    public Task<ApiCallResult<TPage>> GetCursorPageAsync<TItem, TPage>(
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
    public Task<ApiCallResult<T>> SendForValueAsync<T>(
        HttpRequestMessage request,
        CancellationToken cancellationToken,
        Func<HttpStatusCode, string>? describeFailure = null,
        string emptyResponseMessage = "Sales.Api returned an empty response.")
        where T : class =>
        SendAsync(
            request,
            async response => await response.Content.ReadFromJsonAsync<T>(cancellationToken) is { } value
                ? new ApiCallResult<T>(true, value, null)
                : new ApiCallResult<T>(false, null, emptyResponseMessage),
            describeFailure ?? (static status => $"Sales.Api returned HTTP {(int)status}."),
            fallbackValue: null,
            cancellationToken);

    public Task<ApiCallResult<T>> GetAsync<T>(string path, CancellationToken cancellationToken)
        where T : class =>
        SendForValueAsync<T>(new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);

    public Task<ApiCallResult<T>> GetAfterAsync<T>(string path, string? after, CancellationToken cancellationToken)
        where T : class =>
        SendForValueAsync<T>(new HttpRequestMessage(HttpMethod.Get, AppendAfter(path, after)), cancellationToken);

    public Task<ApiCallResult<T>> PostAsync<T>(string path, CancellationToken cancellationToken)
        where T : class =>
        SendForValueAsync<T>(new HttpRequestMessage(HttpMethod.Post, path), cancellationToken);

    public Task<ApiCallResult<T>> PostJsonAsync<T>(
        string path,
        object body,
        CancellationToken cancellationToken,
        Func<HttpStatusCode, string>? describeFailure = null,
        string emptyResponseMessage = "Sales.Api returned an empty response.")
        where T : class =>
        SendForValueAsync<T>(
            new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) },
            cancellationToken,
            describeFailure,
            emptyResponseMessage);

    public Task<ApiCallResult<T>> PutAsync<T>(string path, CancellationToken cancellationToken)
        where T : class =>
        SendForValueAsync<T>(new HttpRequestMessage(HttpMethod.Put, path), cancellationToken);

    public Task<ApiCallResult<T>> PutJsonAsync<T>(string path, object body, CancellationToken cancellationToken)
        where T : class =>
        SendForValueAsync<T>(
            new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(body) },
            cancellationToken);

    public Task<ApiCallResult<T>> DeleteAsync<T>(string path, CancellationToken cancellationToken)
        where T : class =>
        SendForValueAsync<T>(new HttpRequestMessage(HttpMethod.Delete, path), cancellationToken);

    private static string AppendAfter(string path, string? after) =>
        after is null ? path : QueryHelpers.AddQueryString(path, "after", after);

    /// <summary>
    ///     The one place that sends a request to Sales.Api and turns refusals, outages and timeouts into a
    ///     failed result. The caller's own cancellation is still thrown.
    /// </summary>
    private async Task<ApiCallResult<T>> SendAsync<T>(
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
            if (response.StatusCode >= HttpStatusCode.InternalServerError)
                logger.LogWarning("Sales.Api answered {Method} {Path} with HTTP {StatusCode}.",
                    ownedRequest.Method, PathOf(ownedRequest), (int)response.StatusCode);

            ApiCallResult<T> result = response.IsSuccessStatusCode
                ? await readSuccessAsync(response)
                : new ApiCallResult<T>(false, fallbackValue, describeFailure(response.StatusCode))
                {
                    StatusCode = response.StatusCode
                };
            return result with { StaffRoles = ReadStaffRoles(response) };
        }
        catch (JsonException ex)
        {
            // Not an outage: this site and Sales.Api disagree about the shape of the data.
            logger.LogError(ex, "The Sales.Api response to {Method} {Path} could not be read.",
                ownedRequest.Method, PathOf(ownedRequest));
            return new ApiCallResult<T>(false, fallbackValue, UnreadableErrorMessage);
        }
        catch (Exception ex) when (ex is HttpRequestException or ExecutionRejectedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning(ex, "Sales.Api could not be reached for {Method} {Path}.",
                ownedRequest.Method, PathOf(ownedRequest));
            return new ApiCallResult<T>(false, fallbackValue, UnreachableErrorMessage);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Sales.Api did not answer {Method} {Path} in time.",
                ownedRequest.Method, PathOf(ownedRequest));
            return new ApiCallResult<T>(false, fallbackValue, TimeoutErrorMessage);
        }
    }

    // Leaves out the query string, which can hold a cursor.
    private static string? PathOf(HttpRequestMessage request) =>
        request.RequestUri?.IsAbsoluteUri == true
            ? request.RequestUri.AbsolutePath
            : request.RequestUri?.OriginalString.Split('?')[0];

    private static string[]? ReadStaffRoles(HttpResponseMessage response) =>
        response.Headers.TryGetValues(StaffRoles.HeaderName, out IEnumerable<string>? values)
            ? values.SelectMany(value => value.Split(
                ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToArray()
            : null;
}

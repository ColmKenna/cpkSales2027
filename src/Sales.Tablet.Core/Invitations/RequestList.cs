using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Invitations;

/// <summary>The rep's customers with a request for online ordering that needs them, or that they wait for.</summary>
/// <param name="ReadAt">When the server said so.</param>
public sealed record RequestList(DateTimeOffset ReadAt, CustomerRequest[] Requests)
{
    /// <summary>The same without a request that the rep has answered.</summary>
    internal RequestList Without(int contactId) =>
        this with { Requests = [.. Requests.Where(request => request.ContactId != contactId)] };
}

/// <summary>
///     Reads the customers' requests from the server, and keeps the latest list of each rep on the tablet. It has nothing
///     that a rep recorded.
/// </summary>
public sealed class RequestLists(HttpClient http, TabletSettings settings, TimeProvider timeProvider)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    /// <summary>Returns null when the server did not give the list, whatever the reason is.</summary>
    public async Task<RequestList?> DownloadAsync(string accessToken)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        using var request = new HttpRequestMessage(
            HttpMethod.Get, new Uri(settings.SalesApi, "api/v1/staff/rep/online-ordering"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, timeout.Token);
            return response.StatusCode == HttpStatusCode.OK &&
                await response.Content.ReadFromJsonAsync(TabletJson.Default.CustomerRequestArray, timeout.Token) is { } requests
                ? new RequestList(timeProvider.GetLocalNow(), requests)
                : null;
        }
        catch (Exception exception) when (exception is JsonException ||
            NoConnection.Is(exception, CancellationToken.None))
        {
            return null;
        }
    }

    /// <summary>Returns null when the rep has none here, or it can't be read.</summary>
    public async Task<RequestList?> ReadAsync(string repId)
    {
        try
        {
            return JsonSerializer.Deserialize(
                await File.ReadAllBytesAsync(PathOf(repId)), TabletJson.Default.RequestList);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public async Task SaveAsync(string repId, RequestList list)
    {
        try
        {
            await DeviceFile.WriteAsync(
                PathOf(repId), JsonSerializer.SerializeToUtf8Bytes(list, TabletJson.Default.RequestList));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The app reads it again when there is a connection.
        }
    }

    public void Delete(string repId)
    {
        try
        {
            File.Delete(PathOf(repId));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // There is none, or it stays out of reach until the rep signs in again.
        }
    }

    private string PathOf(string repId) =>
        Path.Combine(settings.Folder, "requests", $"{DeviceFile.NameFor(repId)}.json");
}

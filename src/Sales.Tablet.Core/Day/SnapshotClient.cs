using System.Net;
using System.Net.Http.Headers;

namespace Sales.Tablet.Core.Day;

public enum DownloadStatus
{
    Done,
    NoConnection,

    /// <summary>The rep has to sign in again.</summary>
    SignInAgain,

    /// <summary>The account is not a rep's, or is suspended.</summary>
    NotAllowed,
    Failed
}

/// <param name="Content">The snapshot as it was sent, or null unless it was downloaded.</param>
public sealed record SnapshotDownload(DownloadStatus Status, byte[]? Content = null);

/// <summary>Downloads the signed-in rep's day.</summary>
public sealed class SnapshotClient(HttpClient http, TabletSettings settings)
{
    public async Task<SnapshotDownload> DownloadAsync(string accessToken, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, new Uri(settings.SalesApi, "api/v1/staff/rep/snapshots"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
            return response.StatusCode switch
            {
                HttpStatusCode.OK => new SnapshotDownload(
                    DownloadStatus.Done, await response.Content.ReadAsByteArrayAsync(cancellationToken)),
                HttpStatusCode.Unauthorized => new SnapshotDownload(DownloadStatus.SignInAgain),
                HttpStatusCode.Forbidden => new SnapshotDownload(DownloadStatus.NotAllowed),
                _ => new SnapshotDownload(DownloadStatus.Failed)
            };
        }
        catch (Exception exception) when (NoConnection.Is(exception, cancellationToken))
        {
            return new SnapshotDownload(DownloadStatus.NoConnection);
        }
    }
}

internal static class NoConnection
{
    /// <summary>Whether a request failed because the server could not be reached or stopped answering.</summary>
    public static bool Is(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or IOException ||
        (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);
}

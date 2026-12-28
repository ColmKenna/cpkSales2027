using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Calls;

public enum UploadStatus
{
    Done,
    NoConnection,

    /// <summary>The rep has to sign in again.</summary>
    SignInAgain,

    /// <summary>The account is not a rep's, or is suspended.</summary>
    NotAllowed,

    /// <summary>The server could not do it now. Sending the same again can work.</summary>
    Failed,

    /// <summary>The server does not accept it as it is.</summary>
    Refused
}

/// <param name="MayHaveArrived">
///     Whether the server may have saved it without saying so. Null when this try can't have changed that.
/// </param>
/// <param name="Sent">What the server saved, when it did.</param>
public sealed record UploadResult(UploadStatus Status, bool? MayHaveArrived = false, SentCall? Sent = null);

/// <summary>What the server answers when it has a Call.</summary>
/// <param name="Changes">
///     What had changed since the rep recorded it: LocationReassigned, LocationClosed or VisitSettled. The Call was saved
///     all the same.
/// </param>
public sealed record SentCall(int Id, string[] Changes)
{
    public static string? Describe(string change) => change switch
    {
        "LocationReassigned" => "This Location was no longer yours when the Call was sent. The Call is saved all the same.",
        "LocationClosed" => "Head Office had closed this Location for good when the Call was sent.",
        "VisitSettled" => "The one-off or campaign visit had been made, missed or cancelled already, so this Call did not complete it.",
        _ => null
    };
}

/// <summary>A Call as the server takes it. The names are those of the website's request.</summary>
internal sealed record CallUpload(
    Guid SubmissionId,
    string Channel,
    string? PitchNotes,
    StockEntryDto[] Stock,
    CallUpload.Note[] CompetitorNotes,
    int? FollowUpOf,
    int[] OutcomeIds,
    int? OneOffVisitId,
    CallUpload.Capture Captured)
{
    internal sealed record Note(string Text, NoteLink Link, Guid[] ProductIds, int? CategoryId);

    /// <param name="At">When the rep saved the Call, by the tablet's clock.</param>
    internal sealed record Capture(Guid SnapshotId, DateTimeOffset At);

    public static CallUpload Of(CapturedCall call) => new(
        call.Id,
        call.Channel!,
        call.PitchNotes,
        [.. call.Recorded.Select(line => new StockEntryDto(line.ProductId, line.Amount, line.IsLow, line.Unit))],
        [
            .. call.CompetitorNotes.Select(note => new Note(
                note.Text!, note.Link, [.. note.Products.Select(product => product.Id)], note.CategoryId))
        ],
        call.FollowUpOf,
        [.. call.Outcomes.Values],
        call.OneOff?.OneOff.Id,
        new Capture(call.SnapshotId, call.SavedAt!.Value));
}

/// <summary>Sends Calls to the same address as the website does.</summary>
public sealed class CallUploads(
    HttpClient http, TabletSettings settings, ITabletDevice device, ILogger<CallUploads> logger)
{
    public async Task<UploadResult> SendAsync(
        CapturedCall call, string accessToken, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, new Uri(settings.SalesApi, $"api/v1/staff/rep/locations/{call.LocationId}/calls"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Content = JsonContent.Create(CallUpload.Of(call), TabletJson.Default.CallUpload);
        bool hadConnection = device.HasConnection;
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    return await response.Content.ReadFromJsonAsync(TabletJson.Default.SentCall, cancellationToken) is { } sent
                        ? new UploadResult(UploadStatus.Done, Sent: sent)
                        : new UploadResult(UploadStatus.Failed, MayHaveArrived: true);
                case HttpStatusCode.Unauthorized:
                    return new UploadResult(UploadStatus.SignInAgain, MayHaveArrived: null);
                case HttpStatusCode.Forbidden:
                    return new UploadResult(UploadStatus.NotAllowed, MayHaveArrived: null);
            }

            logger.LogWarning("The server answered {Status} to a Call.", (int)response.StatusCode);
            return (int)response.StatusCode is >= 500 or 408 or 429
                ? new UploadResult(UploadStatus.Failed, MayHaveArrived: true)
                : new UploadResult(UploadStatus.Refused);
        }
        catch (JsonException)
        {
            return new UploadResult(UploadStatus.Failed, MayHaveArrived: true);
        }
        catch (Exception exception) when (NoConnection.Is(exception, cancellationToken))
        {
            // Android's own errors don't always say that there was no connection, so what the device knew counts too.
            bool neverLeft = !hadConnection || exception is HttpRequestException
            {
                HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError
                    or HttpRequestError.SecureConnectionError
            };
            return new UploadResult(UploadStatus.NoConnection, neverLeft ? null : true);
        }
    }
}

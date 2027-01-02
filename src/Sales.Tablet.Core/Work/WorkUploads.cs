using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Work;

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
/// <param name="RefusedWith">The HTTP status of the answer, when the server refused it.</param>
public sealed record UploadResult(
    UploadStatus Status, bool? MayHaveArrived = false, SentWork? Sent = null, int? RefusedWith = null);

/// <summary>What the server answers when it has something that the rep recorded.</summary>
/// <param name="Changes">
///     What had changed since the rep recorded it: LocationReassigned, LocationClosed, VisitSettled, OverFreeAllowance,
///     LeadSettled, PositionReplaced, VisitMovedLater, OrderMerged, BranchesLeft, RequestSettled, CannotInvite,
///     SequencedLater, DayPassed, LeadFollowedUp, ProspectClosed, ProspectConverted, DetailsKept, RatedLater, ToldLater,
///     ClosureChanged or MinutesChanged. It was saved all the same.
/// </param>
public sealed record SentWork(int Id, string[] Changes)
{
    /// <summary>
    ///     The Location that a Prospect has now that the server has a Call or an Order there. Null for anything that was not
    ///     sent for a Prospect, and when Head Office closed the Prospect.
    /// </summary>
    public int? LocationId { get; init; }

    /// <summary>When an Order is accepted, or null for anything else or when that has happened.</summary>
    public DateTimeOffset? CutOffAt { get; init; }

    /// <summary>The products that the cut-off will take off an Order.</summary>
    public Guid[] OffSaleIds { get; init; } = [];

    /// <summary>The products in run-out of which more is ordered now than there is.</summary>
    public Guid[] OversoldIds { get; init; } = [];

    /// <summary>Why a visit that the rep moved stays as the office has it: see <see cref="ScheduleConflictDto.Reason" />.</summary>
    public string[] Conflicts { get; init; } = [];

    /// <param name="kind">See <see cref="CapturedWork.Kind" />.</param>
    public static string? Describe(string change, string kind) => change switch
    {
        "LocationReassigned" when kind == "Multi-branch order" => "This Location was no longer yours when the Multi-branch order was sent, so you can't open it on the website. It is saved there in case you get the Location back. Ask your Sales Manager who takes the order now.",
        "LocationReassigned" => $"This Location was no longer yours when the {kind} was sent. The {kind} is saved all the same.",
        "LocationClosed" when kind == "Temporary closure" => "Head Office had closed this Location for good when the Temporary closure was sent, so it changed nothing.",
        "LocationClosed" => $"Head Office had closed this Location for good when the {kind} was sent.",
        "VisitSettled" when kind == "Visit duration" => "The visit had been made, missed or given to someone else already, so its minutes did not change.",
        "VisitSettled" when kind == "Visit decision" => "Something else had happened to the visit by then, such as a Call or a later due date, so this changed nothing. See the Cycle End Digest for what counts now.",
        "MinutesChanged" => "The visit had other minutes by then than at your last Sync, so this changed nothing. See your planner for what counts now.",
        "VisitSettled" when kind == "Visit move" => "The visit had been made or missed already, so it did not move.",
        "VisitSettled" => "The one-off or campaign visit had been made, missed or cancelled already, so this Call did not complete it.",
        "OverFreeAllowance" => "With this Order you have given more free of charge this month than you may, because something else used your allowance since your Sync. The Order is saved all the same. Tell your Sales Manager.",
        "LeadSettled" when kind == "Lead update" => "This Lead had been archived or had become a Prospect already, so this changed nothing.",
        "LeadFollowedUp" => "You followed up this Lead on the website after you archived it here, so it stays open.",
        "LeadSettled" => "The Lead had been closed or converted already, or never arrived. The Prospect is saved without it.",
        "ProspectClosed" when kind is "Call" or "Order" => $"Head Office had decided that this Prospect is a duplicate, so the {kind} is saved for the Location or the Prospect that it turned out to be. Leads and Prospects shows what they decided.",
        "ProspectClosed" => "Head Office had decided that this Prospect is a duplicate, so this changed nothing. Leads and Prospects shows what they decided.",
        "ProspectConverted" => "The Prospect had become a customer, so only details that were missing were added. Ask Head Office to change the others.",
        "DetailsKept" => "Some of these details had been changed since your last Sync, so those stay as they are now. Check them in the app or on the website.",
        "RatedLater" => "You chose another Susceptibility on the website after this, so that one counts. This one is kept with its date.",
        "ToldLater" => "You said on the website after this that you told the customer, so that counts.",
        "ClosureChanged" => "Someone had changed or ended this Location's temporary closure since your last Sync, so this changed nothing. See the Location for what counts now.",
        "PositionReplaced" when kind == "Position correction" => "Someone else had set another position here by then, so that one is used. The one that you took back is not used any more.",
        "PositionReplaced" => "Someone took another position here after you did, so that one is used. Yours is kept as an earlier one.",
        "VisitMovedLater" => "You chose another day for this visit on the website after this, so that one counts.",
        "SequencedLater" => "You chose another sequence on the website after this, so that one counts.",
        "DayPassed" => "The day had passed when this was sent, so it changed nothing.",
        "OrderMerged" => "You had a multi-branch order for this chain on the website already, so this one was added to it. For a product that is on both, the quantities from this tablet count for the branches here. Check it on the website before you save the Draft Orders.",
        "BranchesLeft" => "Some of these branches have been closed for good or have left the chain. They get no Draft Order.",
        "RequestSettled" when kind == "Account request" => "This contact had an account or a request for one already, so that stays as it is. See the Location's contacts after your next Sync.",
        "RequestSettled" => "The customer's request had been answered already, so no other invitation was sent.",
        "CannotInvite" when kind == "Account request" => "The account was not requested. This Location is closed for good, or the contact is no longer active there.",
        "CannotInvite" => "No invitation was sent. This customer's Location is no longer yours or is closed for good, or they are no longer a contact there.",
        _ => null
    };
}

/// <summary>What the server judges an upload by.</summary>
/// <param name="At">When the rep finished it, by the tablet's clock.</param>
internal sealed record Capture(Guid SnapshotId, DateTimeOffset At);

/// <summary>Sends what the rep saved to the server.</summary>
public sealed class WorkUploads(
    HttpClient http, TabletSettings settings, ITabletDevice device, ILogger<WorkUploads> logger)
{
    public async Task<UploadResult> SendAsync(
        CapturedWork work, string accessToken, CancellationToken cancellationToken = default)
    {
        (string path, JsonContent content) = work.ToRequest();
        using var request = new HttpRequestMessage(
            HttpMethod.Post, new Uri(settings.SalesApi, $"api/v1/staff/rep/{path}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Content = content;
        bool hadConnection = device.HasConnection;
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    return await response.Content.ReadFromJsonAsync(TabletJson.Default.SentWork, cancellationToken) is { } sent
                        ? new UploadResult(UploadStatus.Done, Sent: sent)
                        : new UploadResult(UploadStatus.Failed, MayHaveArrived: true);
                case HttpStatusCode.Unauthorized:
                    return new UploadResult(UploadStatus.SignInAgain, MayHaveArrived: null);
                case HttpStatusCode.Forbidden:
                    return new UploadResult(UploadStatus.NotAllowed, MayHaveArrived: null);
            }

            logger.LogWarning("The server answered {Status} to {Kind}.", (int)response.StatusCode, work.Kind);
            return (int)response.StatusCode is >= 500 or 408 or 429
                ? new UploadResult(UploadStatus.Failed, MayHaveArrived: true)
                : new UploadResult(UploadStatus.Refused, RefusedWith: (int)response.StatusCode);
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

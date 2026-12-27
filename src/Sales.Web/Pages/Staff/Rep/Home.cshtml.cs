using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>
///     Where the signed-in rep goes today and what they have recorded, which visits are overdue or due soon, and what was
///     not supplied on their orders.
/// </summary>
public sealed class HomeModel(RepClient api, CustomerAccessClient access) : StaffDataPageModel
{
    /// <summary>The customers' online ordering accounts, with those that wait for a manager last.</summary>
    public CustomerRequest[] Requests { get; private set; } = [];

    /// <summary>What is in the closed list of requests, such as "1 expired invitation, 2 declined".</summary>
    public string RequestsText
    {
        get
        {
            int expired = Requests.Count(request => request.RenewalRequested);
            int awaiting = Requests.Count(request => request.IsAwaiting);
            int declined = Requests.Length - expired - awaiting;
            return string.Join(", ", new[]
            {
                expired == 0 ? null : expired == 1 ? "1 expired invitation" : $"{expired} expired invitations",
                declined == 0 ? null : $"{declined} declined",
                awaiting == 0 ? null : $"{awaiting} awaiting approval"
            }.OfType<string>());
        }
    }

    /// <summary>How many overdue visits, and how many due soon, are in view before the rep asks for the others.</summary>
    public const int FirstVisits = 10;

    /// <summary>Whether the orders that lost products are in view, and not only their number.</summary>
    [BindProperty(SupportsGet = true)] public bool ShowNotSupplied { get; set; }

    public RepHomeDto Home { get; private set; } = null!;

    /// <summary>Where the visit that the rep moved is now.</summary>
    [TempData] public string? Moved { get; set; }

    /// <summary>Why a visit was not moved.</summary>
    [TempData] public string? NotMoved { get; set; }

    [TempData] public string? RenewalMessage { get; set; }

    public async Task<IActionResult> OnPostRenewAsync(int contactId, CancellationToken token)
    {
        var result = await ReadAccessAsync(access.RenewAsync(false, contactId, token));
        RenewalMessage = result.Value != null ? "New invitation sent." : "Unable to send. Check the request and try again.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepHomeDto> result = await ReadAccessAsync(api.GetRepHomeAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Home = result.Value;
        var requests = await ReadAccessAsync(access.RequestsAsync(false, cancellationToken));
        if (requests.Value == null)
            return StaffAccessFilter.Failure(requests.StatusCode);
        Requests = [.. requests.Value.OrderBy(request => request.IsAwaiting)];
        return Page();
    }

    /// <summary>Records that the rep told the customer what was not supplied. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostToldAsync(int locationId, int orderId, CancellationToken cancellationToken) =>
        ShowAgain(orderId, await ReadAccessAsync(api.TellNotSuppliedAsync(locationId, orderId, cancellationToken)));

    /// <summary>Takes it back. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostUndoAsync(int locationId, int orderId, CancellationToken cancellationToken) =>
        ShowAgain(orderId, await ReadAccessAsync(api.UndoToldAsync(locationId, orderId, cancellationToken)));

    /// <summary>Moves a visit in today's sequence. Sending it twice is safe.</summary>
    /// <param name="day">The day that the page showed.</param>
    /// <param name="before">The stop to visit right after this one, or null to visit this one last.</param>
    /// <param name="isUp">Which button the rep used, or null when they dragged the visit.</param>
    public async Task<IActionResult> OnPostSequenceAsync(
        VisitStop stop, DateOnly? day, VisitStop? before, bool? isUp, CancellationToken cancellationToken)
    {
        if (day is not { } shown || !ModelState.IsValid)
            return BadRequest();

        ApiCallResult<SequencedVisitDto> result = await ReadAccessAsync(
            api.MoveInSequenceAsync(stop, shown, before, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            NotMoved = "Today's visits changed while you had this page open, so nothing was moved. These are your visits now.";
            return RedirectToPage(null, null, null, "today");
        }

        if (result.Value is not { } moved)
            return StaffAccessFilter.Failure(result.StatusCode);

        Moved = string.Create(
            CultureInfo.InvariantCulture, $"{PlannedLocationDto.Describe(moved.Location, stop)} is now visit {moved.Number} of {moved.Count}.");

        // The browser focuses the button, so that the rep can go on. At either end only the other button works.
        return RedirectToPage(null, null, null, isUp is { } up
            ? MoveId(stop, up ? moved.Number > 1 : moved.Number == moved.Count)
            : VisitId(stop));
    }

    /// <summary>The id of one of today's visits on the page.</summary>
    public static string VisitId(VisitStop stop) => $"visit-{stop}";

    /// <summary>The id of the button that moves one of today's visits up or down.</summary>
    public static string MoveId(VisitStop stop, bool isUp) => $"{VisitId(stop)}-{(isUp ? "up" : "down")}";

    private IActionResult ShowAgain(int orderId, ApiCallResult<ChangedOrderDto> result) =>
        result.Value is null
            ? StaffAccessFilter.Failure(result.StatusCode)
            : RedirectToPage(null, null, new { ShowNotSupplied = true }, $"not-supplied-{orderId}");
}

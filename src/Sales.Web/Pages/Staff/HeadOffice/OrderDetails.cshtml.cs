using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     A submitted order and what was despatched of it. Pending orders can be held or rejected before cut-off, and held
///     orders can be released or rejected. There are no manual accept controls for Pending orders or line-edit controls.
/// </summary>
public sealed class OrderDetailsModel(HeadOfficeOrdersClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int OrderId { get; set; }

    [BindProperty] public int Revision { get; set; }

    [BindProperty] public string? HoldNote { get; set; }

    [BindProperty] public string? RejectionReason { get; set; }

    /// <summary>Set by this page or the page that records a despatch.</summary>
    [TempData] public string? StatusMessage { get; set; }

    /// <summary>Set by this page or the page that records a despatch, when it could not.</summary>
    [TempData] public string? ProblemMessage { get; set; }

    public HeadOfficeOrderDetailsDto Order { get; private set; } = null!;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostHoldAsync(CancellationToken cancellationToken)
    {
        string note = HoldNote?.Trim() ?? string.Empty;
        if (note.Length is 0 or > CallLimits.MaxHoldNoteLength)
        {
            ModelState.AddModelError(nameof(HoldNote),
                $"Enter a hold note of up to {CallLimits.MaxHoldNoteLength} characters.");
            return await LoadAsync(cancellationToken);
        }

        ApiCallResult<DecidedOrderDto> result = await ReadAccessAsync(
            api.HoldOrderAsync(OrderId, Revision, note, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ProblemMessage = $"Someone else already changed Order {OrderId}, or the order cut-off has passed, so it was not held.";
            return RedirectToPage(new { OrderId });
        }

        if (result.StatusCode == HttpStatusCode.BadRequest)
        {
            ModelState.AddModelError(nameof(HoldNote),
                $"Enter a hold note of up to {CallLimits.MaxHoldNoteLength} characters.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Order {OrderId} is now on hold. It will not accept at the order cut-off.";
        return RedirectToPage(new { OrderId });
    }

    public async Task<IActionResult> OnPostReleaseAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<ReleasedOrderDto> result = await ReadAccessAsync(
            api.ReleaseOrderAsync(OrderId, Revision, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ProblemMessage = $"Someone else already changed Order {OrderId}, so it was not released.";
            return RedirectToPage(new { OrderId });
        }

        if (result.Value is not { } released)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = released.State == "Cancelled"
            ? $"Order {OrderId} was cancelled because every product on it was Unavailable."
            : $"Order {OrderId} is released and accepted immediately.";
        return RedirectToPage(new { OrderId });
    }

    public async Task<IActionResult> OnPostRejectAsync(CancellationToken cancellationToken)
    {
        string reason = RejectionReason?.Trim() ?? string.Empty;
        if (reason.Length is 0 or > CallLimits.MaxRejectionReasonLength)
        {
            ModelState.AddModelError(nameof(RejectionReason),
                $"Enter a reason of up to {CallLimits.MaxRejectionReasonLength} characters.");
            return await LoadAsync(cancellationToken);
        }

        ApiCallResult<DecidedOrderDto> result = await ReadAccessAsync(
            api.RejectOrderAsync(OrderId, Revision, reason, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ProblemMessage = $"Someone else already changed Order {OrderId}, or the order cut-off has passed, so it was not rejected.";
            return RedirectToPage(new { OrderId });
        }

        if (result.StatusCode == HttpStatusCode.BadRequest)
        {
            ModelState.AddModelError(nameof(RejectionReason),
                $"Enter a reason of up to {CallLimits.MaxRejectionReasonLength} characters.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Order {OrderId} is rejected.";
        return RedirectToPage(new { OrderId });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<HeadOfficeOrderDetailsDto> result = await ReadAccessAsync(
            api.GetHeadOfficeOrderAsync(OrderId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Order = result.Value;
        Revision = Order.Revision;
        return Page();
    }
}

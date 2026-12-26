using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>The Held Orders queue (H-06), ordered oldest hold first, where Head Office releases or rejects Orders.</summary>
public sealed class HeldOrdersModel(HeadOfficeOrdersClient api) : StaffDataPageModel
{
    [TempData] public string? StatusMessage { get; set; }

    [TempData] public string? ProblemMessage { get; set; }

    public HeldOrderQueueDto Queue { get; private set; } = null!;

    public (int OrderId, string? Reason, string Problem)? Rejecting { get; private set; }

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostReleaseAsync(int orderId, int revision, CancellationToken cancellationToken)
    {
        ApiCallResult<ReleasedOrderDto> result = await ReadAccessAsync(
            api.ReleaseOrderAsync(orderId, revision, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ProblemMessage = $"Someone else already changed Order {orderId}, so nothing was saved.";
            return RedirectToPage();
        }

        if (result.Value is not { } released)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = released.State == "Cancelled"
            ? $"Order {orderId} was cancelled because every product on it was Unavailable."
            : $"Order {orderId} is released and accepted immediately.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRejectAsync(
        int orderId, int revision, string? reason, CancellationToken cancellationToken)
    {
        string cleaned = reason?.Trim() ?? string.Empty;
        if (cleaned.Length is 0 or > CallLimits.MaxRejectionReasonLength)
        {
            Rejecting = (orderId, reason, $"Enter a reason of up to {CallLimits.MaxRejectionReasonLength} characters.");
            return await LoadAsync(cancellationToken);
        }

        ApiCallResult<DecidedOrderDto> result = await ReadAccessAsync(
            api.RejectOrderAsync(orderId, revision, cleaned, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ProblemMessage = $"Someone else already changed Order {orderId}, so nothing was saved.";
            return RedirectToPage();
        }

        if (result.StatusCode == HttpStatusCode.BadRequest)
        {
            Rejecting = (orderId, reason, $"Enter a reason of up to {CallLimits.MaxRejectionReasonLength} characters.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Order {orderId} is rejected.";
        return RedirectToPage();
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<HeldOrderQueueDto> result = await ReadAccessAsync(api.GetHeldOrdersAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Queue = result.Value;
        return Page();
    }
}

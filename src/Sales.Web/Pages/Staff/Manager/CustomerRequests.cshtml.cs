using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     The online ordering accounts that reps requested (M-17), longest waiting first. A manager approves one, which
///     sends the invitation, or declines it with a reason for the rep.
/// </summary>
public sealed class CustomerRequestsModel(CustomerAccessClient api) : StaffDataPageModel
{
    public CustomerRequest[] Requests { get; private set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    [TempData] public string? ProblemMessage { get; set; }

    /// <summary>The decline that could not be saved, with what the manager typed.</summary>
    public (int ContactId, string? Reason, string Problem)? Declining { get; private set; }

    public Task<IActionResult> OnGetAsync(CancellationToken token) => LoadAsync(token);

    public async Task<IActionResult> OnPostRenewAsync(int contactId, CancellationToken token)
    {
        var result = await ReadAccessAsync(api.RenewAsync(true, contactId, token));
        if (result.Value != null)
            StatusMessage = "New invitation sent.";
        else
            ProblemMessage = "Unable to send. Check the request and try again.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostApproveAsync(int contactId, int revision, CancellationToken token)
    {
        var result = await ReadAccessAsync(api.ApproveAsync(contactId, revision, token));
        switch (result.StatusCode)
        {
            case HttpStatusCode.Conflict:
                ProblemMessage = Changed;
                break;
            case HttpStatusCode.UnprocessableEntity:
                ProblemMessage = "The invitation could not be sent. Try again, or decline the request if the address is wrong.";
                break;
            default:
                if (result.Value == null)
                    return StaffAccessFilter.Failure(result.StatusCode);
                StatusMessage = "Approved. The invitation is sent.";
                break;
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeclineAsync(int contactId, int revision, string? reason, CancellationToken token)
    {
        string cleaned = reason?.Trim() ?? string.Empty;
        if (cleaned.Length is 0 or > CallLimits.MaxRejectionReasonLength)
        {
            Declining = (contactId, reason, $"Enter a reason of up to {CallLimits.MaxRejectionReasonLength} characters.");
            return await LoadAsync(token);
        }

        var result = await ReadAccessAsync(api.DeclineAsync(contactId, revision, cleaned, token));
        if (result.StatusCode == HttpStatusCode.Conflict)
            ProblemMessage = Changed;
        else if (result.Value == null)
            return StaffAccessFilter.Failure(result.StatusCode);
        else
            StatusMessage = "Declined. The rep sees the reason on their home page.";
        return RedirectToPage();
    }

    private const string Changed = "This request changed while you had the page open, so nothing was saved. These are the requests now.";

    private async Task<IActionResult> LoadAsync(CancellationToken token)
    {
        var result = await ReadAccessAsync(api.RequestsAsync(true, token));
        if (result.Value == null)
            return StaffAccessFilter.Failure(result.StatusCode);
        Requests = result.Value;
        return Page();
    }
}

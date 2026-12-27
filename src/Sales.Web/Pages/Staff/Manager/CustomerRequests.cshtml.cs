using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

public sealed class CustomerRequestsModel(CustomerAccessClient api) : StaffDataPageModel
{
    public CustomerRequest[] Requests { get; private set; } = [];

    [TempData] public string? RenewalMessage { get; set; }

    public async Task<IActionResult> OnPostRenewAsync(int contactId, CancellationToken token)
    {
        var result = await ReadAccessAsync(api.RenewAsync(true, contactId, token));
        RenewalMessage = result.Value != null ? "New invitation sent." : "Unable to send. Check the request and try again.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        var result = await ReadAccessAsync(api.RequestsAsync(true, token));
        if (result.Value == null)
            return StaffAccessFilter.Failure(result.StatusCode);
        Requests = result.Value;
        return Page();
    }
}

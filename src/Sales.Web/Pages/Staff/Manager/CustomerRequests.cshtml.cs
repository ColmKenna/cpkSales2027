using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

public sealed class CustomerRequestsModel(CustomerAccessClient api) : StaffDataPageModel
{
    public CustomerRequest[] Requests { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken token)
    {
        var result = await ReadAccessAsync(api.RequestsAsync(true, token));
        if (result.Value == null)
            return StaffAccessFilter.Failure(result.StatusCode);
        Requests = result.Value;
        return Page();
    }
}

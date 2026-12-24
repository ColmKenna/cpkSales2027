using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

public sealed class CustomersModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public string? After { get; set; }

    [BindProperty, Required(ErrorMessage = "Enter a name."), StringLength(CustomerDirectory.MaxNameLength)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Shown on the new customer's own page, which reads the same entry.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public CustomerListDto Customers { get; private set; } = null!;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<CustomerDto> result = await ReadAccessAsync(api.AddCustomerAsync(Name, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), "A customer with this name already exists.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } created)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Added {created.Name}. Now add its locations.";
        return RedirectToPage("./CustomerDetails", new { customerId = created.Id });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<CustomerListDto> result = await ReadAccessAsync(api.GetCustomersAsync(After, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Customers = result.Value;
        return Page();
    }
}

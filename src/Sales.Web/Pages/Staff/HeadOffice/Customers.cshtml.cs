using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

public sealed class CustomersModel(HeadOfficeCustomerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public string? After { get; set; }

    [BindProperty, Required(ErrorMessage = "Enter a name."), StringLength(CustomerDirectory.MaxNameLength)]
    public string Name { get; set; } = string.Empty;

    public CustomerListDto Customers { get; private set; } = null!;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        return await FinishPostAsync(
            api.AddCustomerAsync(Name, cancellationToken),
            nameof(Name),
            "A customer with this name already exists.",
            created => $"Added {created.Name}. Now add its locations.",
            created => RedirectToPage("./CustomerDetails", new { customerId = created.Id }),
            cancellationToken);
    }

    private protected override Task<IActionResult> LoadAsync(CancellationToken cancellationToken) =>
        LoadPageAsync(api.GetCustomersAsync(After, cancellationToken), customers => Customers = customers);
}

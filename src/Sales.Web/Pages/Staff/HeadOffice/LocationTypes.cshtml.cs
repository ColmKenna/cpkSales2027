using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Lists the Location Types and adds one.</summary>
public sealed class LocationTypesModel(HeadOfficeCustomerClient api) : StaffDataPageModel
{
    [BindProperty, Required(ErrorMessage = "Enter a name."), StringLength(CustomerDirectory.MaxNameLength)]
    public string? Name { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public LocationTypeDto[] Types { get; private set; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<LocationTypeDto> result = await ReadAccessAsync(
            api.AddLocationTypeAsync(Name!, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), "Another Location Type already has this name.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } type)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Added {type.Name}.";
        return RedirectToPage();
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<LocationTypeDto[]> result = await ReadAccessAsync(api.GetLocationTypesAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Types = result.Value;
        return Page();
    }
}

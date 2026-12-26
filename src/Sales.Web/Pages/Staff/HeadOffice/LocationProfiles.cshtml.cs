using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Lists the Location Profiles with their defaults, and adds one, which opens its own page.</summary>
public sealed class LocationProfilesModel(HeadOfficeLocationProfileClient api) : StaffDataPageModel
{
    [BindProperty, Required(ErrorMessage = "Enter a name."), StringLength(LocationProfileRules.MaxNameLength)]
    public string? Name { get; set; }

    /// <summary>Shown by the new profile's page.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public LocationProfileDto[] Profiles { get; private set; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<LocationProfileDto> result = await ReadAccessAsync(api.AddProfileAsync(Name!, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), "Another Location Profile already has this name.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } profile)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Added {profile.Name}. Now set its defaults.";
        return RedirectToPage("./LocationProfileDetails", new { profileId = profile.Id });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<LocationProfileDto[]> result = await ReadAccessAsync(api.GetProfilesAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Profiles = result.Value;
        return Page();
    }
}

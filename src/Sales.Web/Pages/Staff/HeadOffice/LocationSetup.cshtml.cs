using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Changes a location's type, Location Profiles and Master Location in one form.</summary>
public sealed class LocationSetupModel(HeadOfficeCustomerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int CustomerId { get; set; }

    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }

    [BindProperty] public SetupForm Chosen { get; set; } = new();

    /// <summary>What the location had when the form was shown.</summary>
    [BindProperty] public SetupForm Replaces { get; set; } = new();

    /// <summary>Shown by the location's page.</summary>
    [TempData] public string? StatusMessage { get; set; }

    [TempData] public string? ErrorMessage { get; set; }

    public LocationSetupChoicesDto Choices { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<LocationSetupChoicesDto> result = await ReadAccessAsync(
            api.GetLocationSetupAsync(CustomerId, LocationId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Choices = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // A value that cannot be read must not pass for "None", which would remove what is saved.
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<LocationSetupDto> result = await ReadAccessAsync(
            api.SetLocationSetupAsync(CustomerId, LocationId, Chosen.ToDto(), Replaces.ToDto(), cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "Someone else changed this location, its Master Location or the Location Type you chose while " +
                "you had the page open, so nothing was saved. The form shows what is saved now. Choose again.";
            return RedirectToPage(new { CustomerId, LocationId });
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = "The type, Location Profiles and Master Location are saved.";
        return RedirectToPage("./LocationDetails", new { CustomerId, LocationId });
    }

    /// <summary>Null means none.</summary>
    public sealed class SetupForm
    {
        public int? TypeId { get; set; }
        public int[] ProfileIds { get; set; } = [];
        public int? MasterLocationId { get; set; }

        internal LocationSetupDto ToDto() => new(TypeId, ProfileIds, MasterLocationId);
    }
}

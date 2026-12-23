using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

public sealed class GeographyModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int? RegionId { get; set; }
    [BindProperty(SupportsGet = true)] public int? CountyId { get; set; }
    [BindProperty(SupportsGet = true)] public string? After { get; set; }

    [BindProperty, Required(ErrorMessage = "Enter a name."), StringLength(100)]
    public string Name { get; set; } = string.Empty;

    [TempData] public string? StatusMessage { get; set; }

    public GeographyDto Geography { get; private set; } = null!;
    public string Level => CountyId.HasValue ? "town" : RegionId.HasValue ? "county" : "region";
    public string Heading => CountyId.HasValue ? $"Towns in {Geography.County!.Name}"
        : RegionId.HasValue ? $"Counties in {Geography.Region!.Name}" : "Regions";

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (ModelState[nameof(RegionId)]?.Errors.Count > 0 || ModelState[nameof(CountyId)]?.Errors.Count > 0 ||
            (CountyId.HasValue && !RegionId.HasValue))
            return BadRequest();

        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<PlaceDto> result = await ReadAccessAsync(
            api.AddPlaceAsync(Name, RegionId, CountyId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), $"A {Level} with this name already exists here.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } created)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Added {created.Name}.";
        if (!RegionId.HasValue)
            return RedirectToPage(new { regionId = created.Id });

        return RedirectToPage(new { regionId = RegionId, countyId = CountyId ?? created.Id });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<GeographyDto> result = await ReadAccessAsync(
            api.GetGeographyAsync(RegionId, CountyId, After, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Geography = result.Value;
        return Page();
    }
}

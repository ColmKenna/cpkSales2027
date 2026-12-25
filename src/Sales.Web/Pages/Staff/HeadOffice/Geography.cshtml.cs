using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

public sealed class GeographyModel(HeadOfficeGeographyClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int? RegionId { get; set; }
    [BindProperty(SupportsGet = true)] public int? CountyId { get; set; }
    [BindProperty(SupportsGet = true)] public string? After { get; set; }

    [BindProperty, Required(ErrorMessage = "Enter a name."), StringLength(GeographyLevel.MaxNameLength)]
    public string Name { get; set; } = string.Empty;

    [TempData] public string? StatusMessage { get; set; }

    public GeographyDto Geography { get; private set; } = null!;

    /// <summary>What this page lists and adds. Null only for a county without its region, which is refused.</summary>
    private GeographyLevel? Listed => GeographyLevel.Under(RegionId, CountyId);

    public string Level => Listed!.Name;
    public string? LevelBelow => Listed!.Below?.Plural;

    public string Heading => (Geography.County ?? Geography.Region) is { } parent
        ? $"{Listed!.Plural} in {parent.Name}"
        : Listed!.Plural;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (ModelState[nameof(RegionId)]?.Errors.Count > 0 || ModelState[nameof(CountyId)]?.Errors.Count > 0 ||
            Listed is null)
            return BadRequest();

        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<PlaceDto> result = await ReadAccessAsync(
            api.AddPlaceAsync(Name, RegionId, CountyId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            string archived = Listed == GeographyLevel.Town ? " It may be archived." : string.Empty;
            ModelState.AddModelError(nameof(Name), $"A {Level} with this name already exists here.{archived}");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } created)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Added {created.Name}.";
        (int regionId, int? countyId) = ListFor(created);
        return RedirectToPage(new { regionId, countyId });
    }

    /// <summary>The list a place opens: the places under it or, for a town, the list it is in.</summary>
    public (int RegionId, int? CountyId) ListFor(PlaceDto place) =>
        RegionId is { } regionId ? (regionId, CountyId ?? place.Id) : (place.Id, null);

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

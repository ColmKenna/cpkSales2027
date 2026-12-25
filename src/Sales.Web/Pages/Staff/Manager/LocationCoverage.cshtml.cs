using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     How often one location is visited, who owns it, through which assignment, who is a specialist there, and who was
///     assigned before.
/// </summary>
public sealed class LocationCoverageModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int Id { get; set; }

    /// <summary>Set by the page that changes the visits.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public LocationCoverageDto Coverage { get; private set; } = null!;

    public CoveredPlaceDto Location => Coverage.Path[^1];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<LocationCoverageDto> result = await ReadAccessAsync(
            api.GetLocationCoverageAsync(Id, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Coverage = result.Value;
        return Page();
    }
}

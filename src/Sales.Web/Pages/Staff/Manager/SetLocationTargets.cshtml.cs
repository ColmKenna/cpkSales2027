using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     Set Targets (M-12) for Locations: search and browse non-prospect customer Locations, see automatic
///     Chain Roll-up on Master Locations without Customer-level aggregation, and open a Location to edit targets.
/// </summary>
public sealed class SetLocationTargetsModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public string? Period { get; set; }

    [BindProperty(SupportsGet = true)] public string? Search { get; set; }

    [BindProperty(SupportsGet = true)] public bool Everywhere { get; set; }

    [BindProperty(SupportsGet = true)] public bool OnlyTargeted { get; set; }

    [BindProperty(SupportsGet = true)] public int? After { get; set; }

    public LocationTargetPageDto TargetPage { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(Period) && !TargetPeriod.TryParse(Period, out _))
            return NotFound();

        ApiCallResult<LocationTargetPageDto> result = await ReadAccessAsync(
            api.GetLocationTargetsAsync(Period, Search, Everywhere, OnlyTargeted, After, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        TargetPage = result.Value;
        return Page();
    }
}

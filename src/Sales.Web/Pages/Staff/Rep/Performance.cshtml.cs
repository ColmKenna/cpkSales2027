using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>Rep Performance (R-10): shows only the signed-in rep's own targets, actuals, Ranges, and Locations.</summary>
public sealed class PerformanceModel(RepClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public string? Period { get; set; }

    public RepPerformanceViewDto View { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(Period) && !TargetPeriod.TryParse(Period, out _))
            return NotFound();

        ApiCallResult<RepPerformanceViewDto> result = await ReadAccessAsync(
            api.GetRepPerformanceAsync(Period, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        View = result.Value;
        return Page();
    }
}

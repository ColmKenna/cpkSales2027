using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

public enum PlannerView
{
    List,
    Map
}

/// <summary>The signed-in rep's week, beside the visits that have no day yet.</summary>
public sealed class PlannerModel(RepClient api) : StaffDataPageModel
{
    /// <summary>Any day of the week to show, or null for this week.</summary>
    [BindProperty(SupportsGet = true)] public DateOnly? Week { get; set; }

    [BindProperty(SupportsGet = true)] public PlannerView View { get; set; }

    /// <summary>The id of the location that is highlighted wherever it appears.</summary>
    [BindProperty(SupportsGet = true)] public int? Selected { get; set; }

    public PlannerDto Planner { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || !Enum.IsDefined(View))
            return BadRequest();

        ApiCallResult<PlannerDto> result = await ReadAccessAsync(api.GetPlannerAsync(Week, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Planner = result.Value;
        return Page();
    }

    /// <summary>The planner's address with one thing changed, such as another week.</summary>
    public string Link(DateOnly? week = null, PlannerView? view = null, int? selected = null) =>
        Url.Page("./Planner", new
        {
            week = (week ?? Planner.WeekStartsOn).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            view = view ?? View,
            selected = selected ?? Selected
        })!;

    /// <summary>The value that marks the links to the location that is selected.</summary>
    public string? Current(PlannedLocationDto location) => location.Location.Id == Selected ? "true" : null;
}

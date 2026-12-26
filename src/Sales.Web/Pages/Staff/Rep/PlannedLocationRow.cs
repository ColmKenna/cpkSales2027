using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What the planner says about a location beneath its name.</summary>
public sealed record PlannedLocationRow(PlannerModel Page, PlannedLocationDto Location);

/// <summary>The forms that give a visit another day.</summary>
/// <param name="From">The day that it is moved from, or null when it needs a day.</param>
public sealed record VisitDayForm(PlannerModel Page, PlannedLocationDto Location, DateOnly? From);

/// <summary>A visit that the rep is about to schedule after its deadline.</summary>
/// <param name="LateFor">The campaigns whose deadline has passed by then.</param>
public sealed record LateVisit(
    int LocationId, string Location, DateOnly? From, DateOnly Day, DateOnly DueBy, IReadOnlyList<CampaignDto> LateFor);

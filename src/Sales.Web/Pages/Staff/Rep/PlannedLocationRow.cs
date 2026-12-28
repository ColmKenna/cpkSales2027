using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What the planner says about a stop beneath its name.</summary>
public sealed record PlannedLocationRow(PlannerModel Page, PlannedLocationDto Location);

/// <summary>The forms that give a visit another day.</summary>
/// <param name="From">The day that it is moved from, or null when it needs a day.</param>
public sealed record VisitDayForm(PlannerModel Page, PlannedLocationDto Location, DateOnly? From);

/// <summary>A visit that the rep is about to schedule after its deadline.</summary>
/// <param name="Location">The location's name.</param>
/// <param name="LateFor">The campaigns whose deadline has passed by then.</param>
/// <param name="OneOff">What a manager asked for, when the visit is a single one-off. Otherwise null.</param>
public sealed record LateVisit(
    VisitStopDto Stop, string Location, DateOnly? From, DateOnly Day, DateOnly DueBy, IReadOnlyList<CampaignDto> LateFor,
    OneOffDto? OneOff);

using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

public enum PlannerView
{
    List,
    Map
}

/// <summary>The signed-in rep's week, beside the visits that need a day.</summary>
public sealed class PlannerModel(RepClient api) : StaffDataPageModel
{
    /// <summary>Any day of the week to show, or null for this week.</summary>
    [BindProperty(SupportsGet = true)] public DateOnly? Week { get; set; }

    [BindProperty(SupportsGet = true)] public PlannerView View { get; set; }

    /// <summary>The id of the location that is highlighted wherever it appears.</summary>
    [BindProperty(SupportsGet = true)] public int? Selected { get; set; }

    public PlannerDto Planner { get; private set; } = null!;

    /// <summary>What happened to the visit that the rep scheduled.</summary>
    [TempData] public string? Message { get; set; }

    /// <summary>Why a visit was not scheduled.</summary>
    public string? Problem { get; private set; }

    /// <summary>The visit that the rep must confirm to schedule after its deadline, or null.</summary>
    public LateVisit? Late { get; private set; }

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    /// <summary>Puts a visit on a day, or moves it there from another one. Sending it twice is safe.</summary>
    public Task<IActionResult> OnPostScheduleAsync(
        int locationId, DateOnly? from, DateOnly? day, bool isLateConfirmed, CancellationToken cancellationToken) =>
        day is null
            ? Task.FromResult<IActionResult>(BadRequest())
            : SaveAsync(locationId, from, day, isLateConfirmed, cancellationToken);

    /// <summary>Takes a visit off its day, so that it needs another. Sending it twice is safe.</summary>
    public Task<IActionResult> OnPostUnscheduleAsync(
        int locationId, DateOnly? from, CancellationToken cancellationToken) =>
        from is null
            ? Task.FromResult<IActionResult>(BadRequest())
            : SaveAsync(locationId, from, day: null, isLateConfirmed: false, cancellationToken);

    private async Task<IActionResult> SaveAsync(
        int locationId, DateOnly? from, DateOnly? day, bool isLateConfirmed, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || !Enum.IsDefined(View))
            return BadRequest();

        Selected = locationId;
        ApiCallResult<ScheduledVisitDto> result = await ReadAccessAsync(
            api.ScheduleVisitAsync(locationId, from, day, isLateConfirmed, cancellationToken));
        if (result.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest)
        {
            IActionResult page = await LoadAsync(cancellationToken);
            if (page is PageResult)
                Problem = result.StatusCode == HttpStatusCode.Conflict
                    ? "This visit was moved, made or cancelled while you had this page open, so nothing was saved. " +
                    "This is your planner now."
                    : $"The visit was not scheduled. {DescribeProblem(locationId, from, day)}";
            return page;
        }

        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);
        if (saved.DueBy is { } dueBy)
        {
            Late = new LateVisit(locationId, saved.Location, from, day!.Value, dueBy);
            return await LoadAsync(cancellationToken);
        }

        Message = day is { } scheduled
            ? $"{saved.Location} is scheduled for {PlannerDto.Name(scheduled)}."
            : $"{saved.Location} is off its day and needs another.";
        return RedirectToPage(null, null, new { week = Iso(Week), view = View, selected = locationId });
    }

    private string DescribeProblem(int locationId, DateOnly? from, DateOnly? day) =>
        day is { } wanted && Planner.Locations.FirstOrDefault(l => l.Location.Id == locationId) is { } location &&
        location.FindProblem(wanted, Planner.Today, from) is { } problem
            ? problem
            : "Choose another day.";

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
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
            week = Iso(week ?? Planner.WeekStartsOn),
            view = view ?? View,
            selected = selected ?? Selected
        })!;

    /// <summary>The location whose visit can be dragged to a day, or null when it has none to schedule.</summary>
    public int? VisitToMove(PlannedLocationDto location) => location.CanSchedule ? location.Location.Id : null;

    /// <summary>The day that such a visit is dragged from, or null when it needs a day.</summary>
    public string? DayToMove(PlannedLocationDto location) => Iso(location.DayToMove);

    /// <summary>A day as addresses and forms have it, such as "2026-12-22".</summary>
    public static string? Iso(DateOnly? day) => day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The value that marks the links to the location that is selected.</summary>
    public string? Current(PlannedLocationDto location) => location.Location.Id == Selected ? "true" : null;
}

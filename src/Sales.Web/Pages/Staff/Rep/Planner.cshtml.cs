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

    /// <summary>What happened to the other visits in the town that did not move with the rest.</summary>
    [TempData] public string? NotMoved { get; set; }

    /// <summary>The town where the rep has just moved a visit, and the days that it moved between.</summary>
    [TempData] public int? MovedTownId { get; set; }

    // TempData doesn't take DateOnly, and gives a date that is text back as DateTime.
    [TempData] public DateTime? MovedFrom { get; set; }
    [TempData] public DateTime? MovedTo { get; set; }

    /// <summary>The offer to move the town's other visits too, or null.</summary>
    public TownMove? TownMove { get; private set; }

    /// <summary>The visit that the rep must confirm to schedule after its deadline, or null.</summary>
    public LateVisit? Late { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await LoadAsync(cancellationToken);
        if (page is PageResult && MovedTownId is { } townId && MovedFrom is { } from && MovedTo is { } to)
            TownMove = Planner.OfferTownMove(townId, DateOnly.FromDateTime(from), DateOnly.FromDateTime(to));
        return page;
    }

    /// <summary>Puts a visit on a day, or moves it there from another one. Sending it twice is safe.</summary>
    public Task<IActionResult> OnPostScheduleAsync(
        VisitStop stop, DateOnly? from, DateOnly? day, bool isLateConfirmed, CancellationToken cancellationToken) =>
        day is null
            ? Task.FromResult<IActionResult>(BadRequest())
            : SaveAsync(stop, from, day, isLateConfirmed, cancellationToken);

    /// <summary>
    ///     Moves other visits in the same town to the day that one has just moved to. Each is saved by itself, so one that
    ///     can't move doesn't hold up the rest. Sending it twice is safe.
    /// </summary>
    /// <param name="stops">Those that the rep ticked.</param>
    /// <param name="lateStops">Those that the page said will be late on that day.</param>
    public async Task<IActionResult> OnPostMoveTownAsync(
        VisitStop[] stops, VisitStop[] lateStops, DateOnly? from, DateOnly? day, CancellationToken cancellationToken)
    {
        if (from is null || day is not { } newDay || !ModelState.IsValid || !Enum.IsDefined(View))
            return BadRequest();

        VisitStop[] chosen = [.. stops.Distinct()];
        int moved = 0;
        foreach (VisitStop stop in chosen)
        {
            ApiCallResult<ScheduledVisitDto> result = await ReadAccessAsync(
                api.ScheduleVisitAsync(stop, from, newDay, lateStops.Contains(stop), cancellationToken));
            if (result.Value is { DueBy: null })
                moved++;
            else if (result.Value is null && result.StatusCode is not
                         (HttpStatusCode.Conflict or HttpStatusCode.BadRequest or HttpStatusCode.NotFound))
                return StaffAccessFilter.Failure(result.StatusCode);
        }

        int left = chosen.Length - moved;
        if (moved > 0 || left == 0)
            Message = moved switch
            {
                0 => "No other visits were moved.",
                1 => $"1 more visit is scheduled for {PlannerDto.Name(newDay)}.",
                _ => $"{moved} more visits are scheduled for {PlannerDto.Name(newDay)}."
            };
        if (left > 0)
            NotMoved = $"{(left == 1 ? "1 visit was not moved. It" : $"{left} visits were not moved. They")} may have been moved, made or given " +
                $"to another rep since, or can't be made on {PlannerDto.Name(newDay)} any more. This is your planner now.";
        return ShowSaved(Selected);
    }

    /// <summary>Takes a visit off its day, so that it needs another. Sending it twice is safe.</summary>
    public Task<IActionResult> OnPostUnscheduleAsync(
        VisitStop stop, DateOnly? from, CancellationToken cancellationToken) =>
        from is null
            ? Task.FromResult<IActionResult>(BadRequest())
            : SaveAsync(stop, from, day: null, isLateConfirmed: false, cancellationToken);

    /// <summary>Sets how long a scheduled visit takes, or the usual time when it is empty. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostDurationAsync(
        VisitStop stop, DateOnly? day, int? minutes, CancellationToken cancellationToken)
    {
        if (day is not { } scheduled || !ModelState.IsValid || !Enum.IsDefined(View))
            return BadRequest();

        Selected = stop.LocationId;
        ApiCallResult<ScheduledVisitDto> result = await ReadAccessAsync(
            api.SetVisitDurationAsync(stop, scheduled, minutes, cancellationToken));
        if (result.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest)
            return await ExplainAsync(
                result.StatusCode,
                () => $"Nothing was saved. Enter a whole number of minutes from {LocationProfileRules.MinVisitMinutes} to " +
                    $"{LocationProfileRules.MaxVisitMinutes}, or leave this empty.",
                cancellationToken);
        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        Message = minutes is { } own
            ? $"{PlannedLocationDto.Describe(saved.Location, stop)} takes {DayLoad.Format(own)} on {PlannerDto.Name(scheduled)}."
            : $"{PlannedLocationDto.Describe(saved.Location, stop)} takes its usual time on {PlannerDto.Name(scheduled)}.";
        return ShowSaved(stop.LocationId);
    }

    private async Task<IActionResult> SaveAsync(
        VisitStop stop, DateOnly? from, DateOnly? day, bool isLateConfirmed, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || !Enum.IsDefined(View))
            return BadRequest();

        Selected = stop.LocationId;
        ApiCallResult<ScheduledVisitDto> result = await ReadAccessAsync(
            api.ScheduleVisitAsync(stop, from, day, isLateConfirmed, cancellationToken));
        if (result.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest)
            return await ExplainAsync(
                result.StatusCode,
                () => $"The visit was not scheduled. {DescribeProblem(stop, from, day)}",
                cancellationToken);

        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);
        if (saved.DueBy is { } dueBy)
        {
            Late = new LateVisit(stop, saved.Location, from, day!.Value, dueBy, saved.Campaigns ?? [], saved.OneOff);
            return await LoadAsync(cancellationToken);
        }

        Message = day is { } scheduled
            ? $"{PlannedLocationDto.Describe(saved.Location, stop)} is scheduled for {PlannerDto.Name(scheduled)}."
            : $"{PlannedLocationDto.Describe(saved.Location, stop)} is off its day and needs another.";
        if (from is { } movedFrom && day is { } movedTo)
            (MovedTownId, MovedFrom, MovedTo) =
                (saved.TownId, movedFrom.ToDateTime(TimeOnly.MinValue), movedTo.ToDateTime(TimeOnly.MinValue));
        return ShowSaved(stop.LocationId);
    }

    private RedirectToPageResult ShowSaved(int? locationId) =>
        RedirectToPage(null, null, new { week = Iso(Week), view = View, selected = locationId });

    /// <summary>Shows the planner as it is now, with why nothing was saved.</summary>
    /// <param name="describeRefusal">Says what was wrong with what the rep sent, once the planner is loaded.</param>
    private async Task<IActionResult> ExplainAsync(
        HttpStatusCode? status, Func<string> describeRefusal, CancellationToken cancellationToken)
    {
        IActionResult page = await LoadAsync(cancellationToken);
        if (page is PageResult)
            Problem = status == HttpStatusCode.Conflict
                ? "This visit was moved, made, cancelled or given to another rep while you had this page open, so nothing was saved. " +
                "This is your planner now."
                : describeRefusal();
        return page;
    }

    private string DescribeProblem(VisitStop stop, DateOnly? from, DateOnly? day) =>
        day is { } wanted && Planner.Locations.FirstOrDefault(l => l.Stop == stop) is { } location &&
        location.FindProblem(wanted, Planner.Today, from, Planner.IsOff(wanted)) is { } problem
            ? problem
            : "Choose another day.";

    private protected override async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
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

    /// <summary>The stop that can be dragged to a day, or null when it has none to schedule.</summary>
    public VisitStop? VisitToMove(PlannedLocationDto location) => location.CanSchedule ? location.Stop : null;

    /// <summary>The day that such a visit is dragged from, or null when it needs a day.</summary>
    public string? DayToMove(PlannedLocationDto location) => Iso(location.DayToMove);

    /// <summary>A day as addresses and forms have it, such as "2026-12-22".</summary>
    public static string? Iso(DateOnly? day) => day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The id of the place on the page where a visit gets another day.</summary>
    public static string VisitId(VisitStop stop, DateOnly? from) => $"visit-{stop}{(from is null ? null : $"-{Iso(from)}")}";

    /// <summary>The value that marks the links to the location that is selected.</summary>
    public string? Current(PlannedLocationDto location) => location.Location.Id == Selected ? "true" : null;
}

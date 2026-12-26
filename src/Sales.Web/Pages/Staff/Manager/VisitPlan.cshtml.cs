using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     Sets how often and for how long one location is visited, whatever its Location Profiles ask for, and the day on
///     which its cycle starts.
/// </summary>
public sealed class VisitPlanModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int Id { get; set; }

    /// <summary>The Visit Frequency as text, so that what cannot be read is not taken for none.</summary>
    [BindProperty] public string? EveryWeeks { get; set; }

    /// <summary>The Visit Duration as text.</summary>
    [BindProperty] public string? Minutes { get; set; }

    [BindProperty] public DateOnly? CycleStart { get; set; }

    /// <summary>
    ///     What was set when the form was shown. It is named, because without a name the boxes above, which have the same
    ///     names as its parts, would stand in for it when it is missing.
    /// </summary>
    [BindProperty(Name = nameof(Seen))] public SeenPlan Seen { get; set; } = new();

    /// <summary>Shown by the location's page.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public VisitPlanDetailsDto Details { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        IActionResult page = await LoadAsync(cancellationToken);
        if (page is PageResult)
            FillForm();
        return page;
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // What the reader typed can be corrected. The rest of the form is the site's own.
        if (ModelState.Any(field => field.Value?.Errors.Count > 0 && field.Key != nameof(CycleStart)))
            return BadRequest();

        int? everyWeeks = ModelState.ReadEveryWeeks(EveryWeeks, nameof(EveryWeeks));
        int? minutes = ModelState.ReadMinutes(Minutes, nameof(Minutes));
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<VisitPlanDto> result = await ReadAccessAsync(api.SetVisitPlanAsync(
            Id, new VisitPlanDto(everyWeeks, minutes, CycleStart), Seen.ToDto(), cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            IActionResult page = await LoadAsync(cancellationToken);
            if (page is not PageResult)
                return page;

            ErrorMessage = "Someone else changed the visits to this Location while you had the page open, so nothing " +
                "was saved. The form shows what is saved now.";
            ModelState.Clear();
            FillForm();
            return page;
        }

        if (result.StatusCode == HttpStatusCode.BadRequest)
        {
            IActionResult page = await LoadAsync(cancellationToken);
            if (page is PageResult)
                ModelState.AddModelError(
                    nameof(CycleStart),
                    VisitPlanRules.FindCycleStartProblem(
                        CycleStart, everyWeeks, Details.Today, Details.Visits.Own.CycleStart) ??
                    "This could not be saved. Check it and try again.");
            return page;
        }

        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = saved.IsEmpty
            ? "The visits here follow the Location Profiles now."
            : "The visits here are saved.";
        return RedirectToPage("./LocationCoverage", new { Id });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<VisitPlanDetailsDto> result = await ReadAccessAsync(
            api.GetVisitPlanAsync(Id, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Details = result.Value;
        return Page();
    }

    private void FillForm()
    {
        VisitPlanDto own = Details.Visits.Own;
        EveryWeeks = own.EveryWeeks?.ToString(CultureInfo.InvariantCulture);
        Minutes = own.Minutes?.ToString(CultureInfo.InvariantCulture);
        CycleStart = own.CycleStart;
        Seen = new SeenPlan { EveryWeeks = own.EveryWeeks, Minutes = own.Minutes, CycleStart = own.CycleStart };
    }

    public sealed class SeenPlan
    {
        public int? EveryWeeks { get; set; }
        public int? Minutes { get; set; }
        public DateOnly? CycleStart { get; set; }

        internal VisitPlanDto ToDto() => new(EveryWeeks, Minutes, CycleStart);
    }
}

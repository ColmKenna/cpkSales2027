using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>Every rep, with how long they work on a day and the travel for each visit. Each one is saved by itself.</summary>
public sealed class RepWorkingDaysModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>The rep whose Working Day was sent.</summary>
    [BindProperty] public string? RepId { get; set; }

    /// <summary>The hours that were sent, as the manager typed them.</summary>
    [BindProperty] public string? Hours { get; set; }

    /// <summary>The Travel Allowance that was sent, as the manager typed it.</summary>
    [BindProperty] public string? TravelMinutes { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public RepWorkingDayDto[] Reps { get; private set; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(RepId))
            return BadRequest();
        int? minutes = ReadWhole(Hours, WorkingDayRules.MaxHours, 60);
        int? travelMinutes = ReadWhole(TravelMinutes, WorkingDayRules.MaxTravelMinutes, 1);
        if (minutes is null || !WorkingDayRules.IsWorkingDay(minutes.Value))
            ModelState.AddModelError(
                nameof(Hours),
                $"Enter 1 to {WorkingDayRules.MaxHours} hours, in quarters of an hour such as 7.25 or 7.5.");
        if (travelMinutes is null || !WorkingDayRules.IsTravel(travelMinutes.Value))
            ModelState.AddModelError(
                nameof(TravelMinutes), $"Enter a whole number of minutes from 0 to {WorkingDayRules.MaxTravelMinutes}.");
        if (!ModelState.IsValid)
            return await ShowAsync(cancellationToken);

        ApiCallResult<RepWorkingDayDto> result = await ReadAccessAsync(
            api.SetRepWorkingDayAsync(RepId, minutes!.Value, travelMinutes!.Value, cancellationToken));
        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"{saved.Name} has a Working Day of {DayLoad.Format(saved.Minutes)} now, with " +
            $"{DayLoad.Format(saved.TravelMinutes)} of travel for each visit.";
        return RedirectToPage();
    }

    /// <summary>Reads a number and multiplies it. Null when it is not a number, too large or then not whole.</summary>
    private static int? ReadWhole(string? text, int max, int factor) =>
        Units.Read(text) is { } number && number >= 0m && number <= max && decimal.IsInteger(number * factor)
            ? (int)(number * factor)
            : null;

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepWorkingDayDto[]> result = await ReadAccessAsync(
            api.GetRepWorkingDaysAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Reps = result.Value;
        return Page();
    }
}

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>Every rep, with what they may do for a customer by themselves. Each one is saved by itself.</summary>
public sealed class RepAllowancesModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>The rep whose allowance was sent.</summary>
    [BindProperty] public string? RepId { get; set; }

    /// <summary>The % that was sent, as the manager typed it.</summary>
    [BindProperty] public string? Percent { get; set; }

    /// <summary>How much the rep may give free of charge in a month, as the manager typed it.</summary>
    [BindProperty] public string? FreePerMonth { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public RepAllowanceDto[] Reps { get; private set; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(RepId))
            return BadRequest();
        decimal percent = Units.Read(Percent) ?? -1m;
        decimal freePerMonth = Units.Read(FreePerMonth) ?? -1m;
        if (!PriceTierRules.IsPercentOff(percent))
            ModelState.AddModelError(nameof(Percent), "Enter a % from 0 and below 100, with at most two decimal places.");
        if (freePerMonth is not (>= 0m and <= CallLimits.MaxFreePerMonth) || !decimal.IsInteger(freePerMonth))
            ModelState.AddModelError(
                nameof(FreePerMonth), $"Enter a whole number from 0 to {CallLimits.MaxFreePerMonth}.");
        if (!ModelState.IsValid)
            return await ShowAsync(cancellationToken);

        ApiCallResult<RepAllowanceDto> result = await ReadAccessAsync(
            api.SetRepAllowanceAsync(RepId, percent, (int)freePerMonth, cancellationToken));
        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = (saved.Percent == 0m
                ? $"{saved.Name} can't lower prices now"
                : $"{saved.Name} can lower a price by up to {Units.Format(saved.Percent)}% now") +
            (saved.FreePerMonth == 0
                ? ", and can't give anything free of charge."
                : $", and can give {saved.FreePerMonth} free of charge each month.");
        return RedirectToPage();
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepAllowanceDto[]> result = await ReadAccessAsync(
            api.GetRepAllowancesAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Reps = result.Value;
        return Page();
    }
}

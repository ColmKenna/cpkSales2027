using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>Every rep, with how far they may lower a price by themselves. Each one is saved by itself.</summary>
public sealed class DiscountAllowancesModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>The rep whose allowance was sent.</summary>
    [BindProperty] public string? RepId { get; set; }

    /// <summary>The % that was sent, as the manager typed it.</summary>
    [BindProperty] public string? Percent { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public DiscountAllowanceDto[] Reps { get; private set; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(RepId))
            return BadRequest();
        if (Units.Read(Percent) is not { } percent || !PriceTierRules.IsPercentOff(percent))
        {
            ModelState.AddModelError(nameof(Percent), "Enter a % from 0 and below 100, with at most two decimal places.");
            return await ShowAsync(cancellationToken);
        }

        ApiCallResult<DiscountAllowanceDto> result = await ReadAccessAsync(
            api.SetDiscountAllowanceAsync(RepId, percent, cancellationToken));
        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = saved.Percent == 0m
            ? $"{saved.Name} can't lower prices now."
            : $"{saved.Name} can lower a price by up to {Units.Format(saved.Percent)}% now.";
        return RedirectToPage();
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<DiscountAllowanceDto[]> result = await ReadAccessAsync(
            api.GetDiscountAllowancesAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Reps = result.Value;
        return Page();
    }
}

using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Creates a Spend Threshold promotion, which takes an amount off an Order that comes to enough.</summary>
public sealed class CreateSpendThresholdModel(HeadOfficePromotionClient api) : PageModel
{
    [BindProperty, Required(ErrorMessage = "Enter a name."), StringLength(PromotionRules.MaxNameLength)]
    public string? Name { get; set; }

    /// <summary>What the Order must come to, as text with a decimal point.</summary>
    [BindProperty] public string? MinimumSpend { get; set; }

    /// <summary>What comes off the Order, as text with a decimal point.</summary>
    [BindProperty] public string? Discount { get; set; }

    /// <summary>Shown by the list of promotions.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        decimal? spend = Units.Read(MinimumSpend), discount = Units.Read(Discount);
        bool isSpend = spend is { } least && CatalogLimits.IsPrice(least);
        if (!isSpend)
            ModelState.AddModelError(nameof(MinimumSpend),
                "Enter an amount above zero, such as 500.00, with at most two decimal places.");
        if (discount is not { } off || !CatalogLimits.IsPrice(off))
            ModelState.AddModelError(nameof(Discount),
                "Enter an amount above zero, such as 25.00, with at most two decimal places.");
        else if (isSpend && off >= spend)
            ModelState.AddModelError(nameof(Discount), "Enter less than the Customer must spend.");
        if (!ModelState.IsValid)
            return Page();

        var threshold = new NewSpendThresholdDto(Name!, spend!.Value, discount!.Value);
        ApiCallResult<ChangedPromotionDto> result = await api.AddSpendThresholdAsync(threshold, cancellationToken);
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), "A live promotion already has this name.");
            return Page();
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"{threshold.Name.Trim()} is live.";
        return RedirectToPage("./Promotions");
    }
}

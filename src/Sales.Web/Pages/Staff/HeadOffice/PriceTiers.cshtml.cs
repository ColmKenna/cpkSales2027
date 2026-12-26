using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Lists the Price Tiers, and creates one of either kind, which opens its own page.</summary>
public sealed class PriceTiersModel(HeadOfficePriceTierClient api) : StaffDataPageModel
{
    internal const string Percentage = "Percentage";
    internal const string PriceList = "PriceList";

    internal const string PercentOffProblem =
        "Enter a % above 0 and below 100, with at most two decimal places.";

    [BindProperty, Required(ErrorMessage = "Enter a name."), StringLength(PriceTierRules.MaxNameLength)]
    public string? Name { get; set; }

    [BindProperty, AllowedValues(Percentage, PriceList)] public string Kind { get; set; } = Percentage;

    /// <summary>Text with a decimal point, whatever the server's language is. A price-list tier ignores it.</summary>
    [BindProperty] public string? PercentOff { get; set; }

    /// <summary>Shown by the new tier's page.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public PriceTierDto[] Tiers { get; private set; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        decimal? percentOff = Kind == Percentage ? ReadPercentOff(PercentOff) : null;
        if (Kind == Percentage && percentOff is null)
            ModelState.AddModelError(nameof(PercentOff), PercentOffProblem);
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<PriceTierDto> result = await ReadAccessAsync(api.AddTierAsync(Name!, percentOff, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), "Another Price Tier already has this name.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } tier)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = tier.IsPriceList
            ? $"Created {tier.Name}. Now set its prices."
            : $"Created {tier.Name}. Set prices for any products that differ from its default.";
        return RedirectToPage("./PriceTierDetails", new { tierId = tier.Id });
    }

    /// <summary>Reads a % that a tier can take off every product. Null when it is no such number.</summary>
    internal static decimal? ReadPercentOff(string? text) =>
        Units.Read(text) is { } percent && PriceTierRules.IsDefaultPercentOff(percent) ? percent : null;

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<PriceTierDto[]> result = await ReadAccessAsync(api.GetTiersAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Tiers = result.Value;
        return Page();
    }
}

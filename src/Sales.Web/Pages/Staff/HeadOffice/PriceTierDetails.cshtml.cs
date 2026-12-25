using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Shows one Price Tier with the products that it has its own price for, takes such a price away, changes the
///     default discount and renames the tier. <see cref="PriceTierProductsModel" /> sets the prices.
/// </summary>
public sealed class PriceTierDetailsModel(HeadOfficePriceTierClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int TierId { get; set; }

    /// <summary>The SKU of the last product on the page before this one.</summary>
    [BindProperty(SupportsGet = true), StringLength(CatalogLimits.MaxSkuLength)]
    public string? After { get; set; }

    // Not marked as required, because the page's other forms do not send it.
    [BindProperty, StringLength(PriceTierRules.MaxNameLength)] public string? NewName { get; set; }

    /// <summary>Text with a decimal point, whatever the server's language is.</summary>
    [BindProperty] public string? PercentOff { get; set; }

    /// <summary>Also set by the pages that create a tier and that set its prices.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public PriceTierPricesDto Details { get; private set; } = null!;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowAsync(cancellationToken);

    public async Task<IActionResult> OnPostRenameAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(NewName))
            ModelState.AddModelError(nameof(NewName), "Enter a name.");
        if (!ModelState.IsValid)
            return await ShowAsync(cancellationToken);

        ApiCallResult<PriceTierNameDto> result = await ReadAccessAsync(
            api.RenameTierAsync(TierId, NewName!, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(NewName), "Another Price Tier already has this name.");
            return await ShowAsync(cancellationToken);
        }

        if (result.Value is not { } renamed)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Renamed to {renamed.Name}.";
        return RedirectToPage(new { TierId });
    }

    public async Task<IActionResult> OnPostPercentOffAsync(CancellationToken cancellationToken)
    {
        if (PriceTiersModel.ReadPercentOff(PercentOff) is not { } percentOff)
        {
            ModelState.AddModelError(nameof(PercentOff), PriceTiersModel.PercentOffProblem);
            return await ShowAsync(cancellationToken);
        }

        ApiCallResult<PriceTierPercentOffDto> result = await ReadAccessAsync(
            api.SetPercentOffAsync(TierId, percentOff, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"The default is now {TierTermsDto.DescribePercentOff(percentOff)}.";
        return RedirectToPage(new { TierId });
    }

    /// <summary>Takes away the tier's own price for a product, if it is still the one that the reader saw.</summary>
    public async Task<IActionResult> OnPostRemoveAsync(
        Guid productId, string? seenFixedPrice, string? seenPercentOff, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        var seen = new TierTermsDto(Units.Read(seenFixedPrice), Units.Read(seenPercentOff));
        ApiCallResult<SavedTierTermsDto> result = await ReadAccessAsync(api.SetTermsAsync(
            TierId, [new TierTermsChangeDto(productId, TierTermsDto.None, Units.Each, seen)], cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "Someone else changed this product's price while you had the page open, so nothing was " +
                "removed. This is what the tier has now.";
            return await ShowAsync(cancellationToken);
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        ApiCallResult<PriceTierPricesDto> now = await ReadAccessAsync(
            api.GetPricesAsync(TierId, [productId], cancellationToken));
        StatusMessage = now.Value?.Prices is [var price]
            ? $"Removed the price for {price.Product.Name}. In this tier it is now {price.PriceText}."
            : "Removed the price.";
        return RedirectToPage(new { TierId });
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        if (ModelState.GetFieldValidationState(nameof(TierId)) == ModelValidationState.Invalid ||
            ModelState.GetFieldValidationState(nameof(After)) == ModelValidationState.Invalid)
            return BadRequest();

        ApiCallResult<PriceTierPricesDto> result = await ReadAccessAsync(api.GetTierAsync(TierId, After, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Details = result.Value;

        // What was typed stays only in the form that was sent.
        NewName ??= Details.Tier.Name;
        if (!ModelState.ContainsKey(nameof(PercentOff)))
            PercentOff = Details.Tier.PercentOff is { } percent ? Units.Format(percent) : null;
        return Page();
    }
}

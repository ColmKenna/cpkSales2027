using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Creates a Spend Threshold promotion, which takes an amount off an Order that comes to enough.</summary>
public sealed class CreateSpendThresholdModel(HeadOfficePromotionClient api) : PromotionFormModel(api)
{
    /// <summary>What the Order must come to, as text with a decimal point.</summary>
    [BindProperty] public string? MinimumSpend { get; set; }

    /// <summary>What comes off the Order, as text with a decimal point.</summary>
    [BindProperty] public string? Discount { get; set; }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await LoadAsync(cancellationToken);
        if (page is not PageResult || IsOnlySearching())
            return page;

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
            return page;

        var threshold = new NewSpendThresholdDto(Name!, spend!.Value, discount!.Value, Reach.ToDto(), AcceptedOverlaps);
        ApiCallResult<AddedPromotionDto> result = await ReadAccessAsync(
            Api.AddSpendThresholdAsync(threshold, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            AddDuplicateNameError();
            return page;
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        return ShowResult(result.Value);
    }

    private protected override Task<IActionResult> LoadOfferAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IActionResult>(Page());
}

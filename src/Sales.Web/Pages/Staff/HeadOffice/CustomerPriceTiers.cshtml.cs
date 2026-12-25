using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Chooses a Customer's Price Tiers, and shows what some products cost the Customer with the saved ones.</summary>
public sealed class CustomerPriceTiersModel(HeadOfficePriceTierClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int CustomerId { get; set; }

    /// <summary>The tiers that are ticked. None removes them all.</summary>
    [BindProperty] public int[] TierIds { get; set; } = [];

    /// <summary>The tiers that the Customer had when the form was shown.</summary>
    [BindProperty] public int[] Replaces { get; set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    [TempData] public string? ErrorMessage { get; set; }

    public CustomerPriceTiersDto Details { get; private set; } = null!;

    /// <summary>Which Locations have the tiers.</summary>
    public string LocationsText => Details.LocationCount switch
    {
        0 => $"{Details.Customer.Name} has no Locations yet. Those that you add will have these Price Tiers.",
        1 => $"They count for {Details.Customer.Name}'s only Location, and for any that you add later.",
        _ => $"They count for all {Details.LocationCount} Locations of {Details.Customer.Name}, and for any that you add later."
    };

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<CustomerPriceTiersDto> result = await ReadAccessAsync(
            api.GetCustomerTiersAsync(CustomerId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Details = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // A value that cannot be read must not pass for one that is not ticked.
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<SetCustomerPriceTiersDto> result = await ReadAccessAsync(
            api.SetCustomerTiersAsync(CustomerId, new SetCustomerPriceTiersDto(TierIds, Replaces), cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
            ErrorMessage = "Someone else changed this Customer's Price Tiers while you had the page open, so nothing was " +
                "saved. The page shows what is saved now. Choose again.";
        else if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);
        else
            StatusMessage = TierIds.Length == 0
                ? "Saved. The Customer has no Price Tiers now and pays the Base Price."
                : "Saved. The new prices apply from now on. Check the sample below.";

        return RedirectToPage(new { CustomerId });
    }
}

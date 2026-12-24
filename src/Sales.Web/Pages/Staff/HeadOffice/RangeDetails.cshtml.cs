using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Shows one Range with its products. An archived one can only be read, copied and un-archived.</summary>
public sealed class RangeDetailsModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int RangeId { get; set; }

    /// <summary>The SKU of the last product on the page before this one.</summary>
    [BindProperty(SupportsGet = true), StringLength(CatalogLimits.MaxSkuLength)]
    public string? After { get; set; }

    /// <summary>Set by the pages that create, copy or archive a Range, and that add products to it or remove them.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public RangeDetailsDto Details { get; private set; } = null!;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowAsync(cancellationToken);

    public async Task<IActionResult> OnPostUnarchiveAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<UnarchivedRangeDto> result = await ReadAccessAsync(
            api.UnarchiveRangeAsync(RangeId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "Another active Range has this name now, so nothing was un-archived. To put these products " +
                "back on sale, copy this Range under another name.";
            return await ShowAsync(cancellationToken);
        }

        if (result.Value is not { } range)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = range switch
        {
            { WasArchived: false } => $"{range.Name} is Active already, so nothing changed.",
            { BackOnSale: 0 } => $"Un-archived {range.Name}. No product was off sale.",
            { BackOnSale: 1 } => $"Un-archived {range.Name}. 1 product is Active again.",
            _ => $"Un-archived {range.Name}. {range.BackOnSale} products are Active again."
        };
        return RedirectToPage("./RangeDetails", new { RangeId });
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<RangeDetailsDto> result = await ReadAccessAsync(
            api.GetRangeAsync(RangeId, After, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Details = result.Value;
        return Page();
    }
}

using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Shows who would notice that a product goes off sale, and retires it once the reader confirms.</summary>
public sealed class RetireProductModel(HeadOfficeCatalogClient api) : StaffDataPageModel
{
    [FromRoute] public Guid ProductId { get; set; }

    /// <summary>Shown by the product's own page.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public ProductRetirementDto Retirement { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<ProductRetirementDto> result = await ReadAccessAsync(
            api.PreviewRetirementAsync(ProductId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
            return ShowAlreadyRetired();
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Retirement = result.Value;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RetiredProductDto> result = await ReadAccessAsync(
            api.RetireProductAsync(ProductId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
            return ShowAlreadyRetired();
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = "The product is retired. Nobody can add it to an Order now.";
        return RedirectToPage("./ProductDetails", new { ProductId });
    }

    /// <summary>Someone else retired it first, or the reader came back to this page afterwards.</summary>
    private RedirectToPageResult ShowAlreadyRetired()
    {
        StatusMessage = "This product was retired already, so nothing changed.";
        return RedirectToPage("./ProductDetails", new { ProductId });
    }
}

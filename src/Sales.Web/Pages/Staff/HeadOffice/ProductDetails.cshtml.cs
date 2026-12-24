using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>One product, with its current base price, the form that changes it and every price before it.</summary>
public sealed class ProductDetailsModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public Guid ProductId { get; set; }

    [BindProperty, Required(ErrorMessage = "Enter a base price."), Price, Display(Name = "Base price")]
    public decimal? BasePrice { get; set; }

    /// <summary>The price that the form showed as current.</summary>
    [BindProperty] public decimal? ReplacesPrice { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public ProductDetailsDto Product { get; private set; } = null!;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (ReplacesPrice is not { } replacesPrice)
            return BadRequest();
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<CatalogItemDto> result = await ReadAccessAsync(
            api.ChangeBasePriceAsync(ProductId, BasePrice!.Value, replacesPrice, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(BasePrice),
                "Someone else changed this price while you had the page open, so yours was not saved. " +
                "The current price is now shown above. Change it again if yours is still right.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } changed)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"The base price is now {changed.UnitPrice:C}.";
        return RedirectToPage(new { ProductId });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<ProductDetailsDto> result = await ReadAccessAsync(api.GetProductAsync(ProductId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Product = result.Value;
        return Page();
    }
}

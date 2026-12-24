using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     One product, with the forms that change its base price and its restriction group, and every price it
///     has had.
/// </summary>
public sealed class ProductDetailsModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public Guid ProductId { get; set; }

    [BindProperty, Required(ErrorMessage = "Enter a base price."), Price, Display(Name = "Base price")]
    public decimal? BasePrice { get; set; }

    /// <summary>The price that the form showed as current.</summary>
    [BindProperty] public decimal? ReplacesPrice { get; set; }

    /// <summary>The restriction group that the product is in, or null for none.</summary>
    [BindProperty] public int? RestrictionGroupId { get; set; }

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

    public async Task<IActionResult> OnPostRestrictionGroupAsync(CancellationToken cancellationToken)
    {
        // A value that cannot be read must not pass for "None", which would lift the restriction.
        if (ModelState.GetFieldValidationState(nameof(RestrictionGroupId)) == ModelValidationState.Invalid)
            return BadRequest();

        ApiCallResult<ProductRestrictionDto> result = await ReadAccessAsync(
            api.SetRestrictionGroupAsync(ProductId, RestrictionGroupId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            // This form sends no price, so the page must not ask for one.
            ModelState.Clear();
            ModelState.AddModelError(nameof(RestrictionGroupId),
                "Someone else has just archived or deleted that group, so nothing was saved. Choose another one.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = saved.RestrictionGroupId is null
            ? "The product is not in a restriction group."
            : "The restriction group is saved.";
        return RedirectToPage(new { ProductId });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<ProductDetailsDto> result = await ReadAccessAsync(api.GetProductAsync(ProductId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Product = result.Value;
        RestrictionGroupId = Product.RestrictionGroupId;
        return Page();
    }
}

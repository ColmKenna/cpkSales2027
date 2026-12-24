using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Adds a product with only the details it needs to go on sale, in the category it is opened from.</summary>
public sealed class AddProductModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int CategoryId { get; set; }

    [BindProperty, Required(ErrorMessage = "Enter a code."), StringLength(CatalogLimits.MaxSkuLength)]
    public string Code { get; set; } = string.Empty;

    [BindProperty, Required(ErrorMessage = "Enter a name."), StringLength(CatalogLimits.MaxNameLength)]
    public string Name { get; set; } = string.Empty;

    [BindProperty, Required(ErrorMessage = "Enter a base price."), Display(Name = "Base price")]
    public decimal? BasePrice { get; set; }

    /// <summary>Shown on the category's page, which reads the same entry.</summary>
    [TempData] public string? StatusMessage { get; set; }

    /// <summary>The categories from the top of the tree down to the one that the product goes in.</summary>
    public CategoryLinkDto[] CategoryPath { get; private set; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (BasePrice is { } price && !CatalogLimits.IsPrice(price))
            ModelState.AddModelError(nameof(BasePrice),
                $"Enter a price above zero and up to {CatalogLimits.MaxUnitPrice:N0}, with at most two decimal places.");
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<CatalogItemDto> result = await ReadAccessAsync(
            api.AddProductAsync(CategoryId, Code, Name, BasePrice!.Value, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Code), "Another product already has this code.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } created)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Added {created.Name} ({created.Sku}).";
        return RedirectToPage("./Categories", new { CategoryId });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<CategoryPageDto> category = await ReadAccessAsync(
            api.GetCategoryAsync(CategoryId, afterSku: null, cancellationToken));
        if (category.Value is null)
            return StaffAccessFilter.Failure(category.StatusCode);

        CategoryPath = category.Value.Path;
        return Page();
    }
}

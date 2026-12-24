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

    [BindProperty, Required(ErrorMessage = "Enter a base price."), Price, Display(Name = "Base price")]
    public decimal? BasePrice { get; set; }

    /// <summary>How the product is sold.</summary>
    [BindProperty] public MeasureForm Measure { get; set; } = new();

    /// <summary>Shown on the category's page, which reads the same entry.</summary>
    [TempData] public string? StatusMessage { get; set; }

    /// <summary>The categories from the top of the tree down to the one that the product goes in.</summary>
    public CategoryLinkDto[] CategoryPath { get; private set; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (Measure.Read(ModelState, nameof(Measure)) is not { } measure || !ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<CatalogItemDto> result = await ReadAccessAsync(
            api.AddProductAsync(CategoryId, Code, Name, BasePrice!.Value, measure, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Code), "Another product already has this code.");
            return await LoadAsync(cancellationToken);
        }

        // The category may have been archived since the page opened, and then its own page says so.
        if (result.StatusCode == HttpStatusCode.NotFound)
            return RedirectToPage("./Categories", new { CategoryId });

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

        if (category.Value.IsArchived)
            return RedirectToPage("./Categories", new { CategoryId });

        CategoryPath = category.Value.Path;
        return Page();
    }
}

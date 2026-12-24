using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Finds products anywhere in the catalogue by code, name, brand, supplier and category together.</summary>
public sealed class ProductsModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    /// <summary>Words that the products' names and codes contain.</summary>
    [BindProperty(SupportsGet = true), StringLength(CatalogLimits.MaxNameLength)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)] public int? BrandId { get; set; }

    [BindProperty(SupportsGet = true)] public int? SupplierId { get; set; }

    /// <summary>The category that the products are in or beneath.</summary>
    [BindProperty(SupportsGet = true)] public int? CategoryId { get; set; }

    /// <summary>Whether to find unavailable products and those in archived categories too.</summary>
    [BindProperty(SupportsGet = true)] public bool IncludeUnavailable { get; set; }

    /// <summary>The SKU of the last product on the page before this one.</summary>
    [BindProperty(SupportsGet = true), StringLength(CatalogLimits.MaxSkuLength)]
    public string? After { get; set; }

    public ProductMatchesDto Products { get; private set; } = null!;

    public SearchChoicesDto Choices { get; private set; } = null!;

    public bool IsFiltered =>
        !string.IsNullOrWhiteSpace(Search) || BrandId is not null || SupplierId is not null || CategoryId is not null;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<FoundProductsDto> result = await ReadAccessAsync(api.SearchProductsAsync(
            new ProductSearchDto(Search, BrandId, SupplierId, CategoryId, IncludeUnavailable), After, cancellationToken));
        if (result.Value is not { } found)
            return StaffAccessFilter.Failure(result.StatusCode);

        Products = found.Products;
        Choices = found.Choices;
        return Page();
    }

    /// <summary>The address of a page of the same search.</summary>
    /// <param name="after">The SKU to continue after, or null for the first page.</param>
    public string? LinkTo(string? after) => Url.Page("./Products", new
    {
        Search, BrandId, SupplierId, CategoryId, IncludeUnavailable = IncludeUnavailable ? "true" : null, After = after
    });

    internal static IEnumerable<SelectListItem> Options(ProductListItemDto[] entries) =>
        entries.Select(entry => Option(entry.Id, entry.Name, entry.IsArchived));

    internal static IEnumerable<SelectListItem> Options(CategoryMatchDto[] categories) =>
        categories.Select(category => Option(category.Id, string.Join(" > ", category.Path), category.IsArchived));

    private static SelectListItem Option(int id, string name, bool isArchived) =>
        new(isArchived ? $"{name} (archived)" : name, id.ToString(CultureInfo.InvariantCulture));
}

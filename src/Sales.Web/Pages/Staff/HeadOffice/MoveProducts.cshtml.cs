using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Moves many products from one category to another. The reader filters the category's own products, chooses
///     where they go, and unticks the ones that should stay. Only the products ticked on the page are moved.
/// </summary>
public sealed class MoveProductsModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int CategoryId { get; set; }

    /// <summary>Words that the products' names and codes contain.</summary>
    [BindProperty(SupportsGet = true), StringLength(CatalogLimits.MaxNameLength)]
    public string? Filter { get; set; }

    /// <summary>The SKU of the last product on the page before this one.</summary>
    [BindProperty(SupportsGet = true), StringLength(CatalogLimits.MaxSkuLength)]
    public string? After { get; set; }

    [BindProperty(SupportsGet = true)] public int? DestinationId { get; set; }

    /// <summary>The name to look for a destination by.</summary>
    [BindProperty(SupportsGet = true), StringLength(ProductCategory.MaxNameLength)]
    public string? Search { get; set; }

    /// <summary>The ticked products. Every listed product starts ticked.</summary>
    [BindProperty] public Guid[] ProductIds { get; set; } = [];

    /// <summary>Shown by the category's own page, which a move leads back to.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public CategoryProductsDto Products { get; private set; } = null!;

    /// <summary>From the top of the tree to the chosen destination. Empty until one is chosen.</summary>
    public CategoryLinkDto[] Destination { get; private set; } = [];

    /// <summary>Whether the chosen destination is archived, so that it takes no products.</summary>
    public bool IsDestinationArchived { get; private set; }

    /// <summary>The categories found, or null before a search.</summary>
    public CategoryMatchesDto? Matches { get; private set; }

    public CategoryLinkDto Category => Products.Path[^1];

    public bool IsSameCategory => DestinationId == CategoryId;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        IActionResult result = await LoadAsync(cancellationToken);
        if (Products is not null)
            ProductIds = [.. Products.Products.Select(product => product.Id)];
        return result;
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || DestinationId is not { } destinationId || IsSameCategory)
            return BadRequest();
        if (ProductIds.Length == 0)
        {
            ModelState.AddModelError(nameof(ProductIds), "Tick at least one product to move.");
            return await LoadAsync(cancellationToken);
        }

        ApiCallResult<MovedProductsDto> result = await ReadAccessAsync(
            api.MoveProductsAsync(CategoryId, destinationId, ProductIds, cancellationToken));

        // The destination may have been archived since the page opened, and then the page says so.
        if (result.StatusCode == HttpStatusCode.NotFound)
            return await LoadAsync(cancellationToken);
        if (result.Value is not { } moved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = moved.Describe(ProductIds.Length);
        return RedirectToPage("./Categories", new { CategoryId });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<CategoryProductsDto> products = await ReadAccessAsync(
            api.GetCategoryProductsAsync(CategoryId, Filter, After, cancellationToken));
        if (products.Value is null)
            return StaffAccessFilter.Failure(products.StatusCode);

        Products = products.Value;
        if (DestinationId is { } destinationId)
        {
            ApiCallResult<CategoryPageDto> destination = await ReadAccessAsync(
                api.GetCategoryAsync(destinationId, null, cancellationToken));
            if (destination.Value is null)
                return StaffAccessFilter.Failure(destination.StatusCode);

            Destination = destination.Value.Path;
            IsDestinationArchived = destination.Value.IsArchived;
        }

        if (string.IsNullOrWhiteSpace(Search))
            return Page();

        ApiCallResult<CategoryMatchesDto> matches = await ReadAccessAsync(
            api.SearchCategoriesAsync(Search, cancellationToken));
        if (matches.Value is null)
            return StaffAccessFilter.Failure(matches.StatusCode);

        Matches = matches.Value;
        return Page();
    }
}

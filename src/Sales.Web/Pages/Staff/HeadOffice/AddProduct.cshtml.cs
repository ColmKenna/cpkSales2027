using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Adds a product with only the details it needs to go on sale, in the category it is opened from and, if Head Office
///     chooses one, in a Range.
/// </summary>
public sealed class AddProductModel(HeadOfficeCatalogClient api, HeadOfficeRangeClient ranges) : StaffDataPageModel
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

    /// <summary>The Range to put the product in, or null for none.</summary>
    [BindProperty, Display(Name = "Range")] public int? RangeId { get; set; }

    /// <summary>The categories from the top of the tree down to the one that the product goes in.</summary>
    public CategoryLinkDto[] CategoryPath { get; private set; } = [];

    /// <summary>The active Ranges, by name.</summary>
    public RangeDto[] Ranges { get; private set; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (Measure.Read(ModelState, nameof(Measure)) is not { } measure || !ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<CatalogItemDto> result = await ReadAccessAsync(
            api.AddProductAsync(CategoryId, Code, Name, BasePrice!.Value, measure, RangeId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Code), "Another product already has this code.");
            return await LoadAsync(cancellationToken);
        }

        // This page has checked everything else that the API would refuse.
        if (result.StatusCode == HttpStatusCode.BadRequest && RangeId is not null)
        {
            ModelState.AddModelError(nameof(RangeId),
                "That Range is no longer active, so nothing was saved. Choose another one, or None.");
            return await LoadAsync(cancellationToken);
        }

        // The category may have been archived since the page opened, and then its own page says so.
        if (result.StatusCode == HttpStatusCode.NotFound)
            return RedirectToPage("./Categories", new { CategoryId });

        if (result.Value is not { } created)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = RangeId is null
            ? $"Added {created.Name} ({created.Sku})."
            : $"Added {created.Name} ({created.Sku}) and put it in the Range.";
        return RedirectToPage("./Categories", new { CategoryId });
    }

    private protected override async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        Task<ApiCallResult<CategoryPageDto>> categoryTask =
            api.GetCategoryAsync(CategoryId, afterSku: null, cancellationToken);
        Task<ApiCallResult<RangeAvailabilityDto[]>> rangesTask = ranges.GetRangesAsync(archived: false, cancellationToken);
        await Task.WhenAll(categoryTask, rangesTask);

        (CategoryPageDto? category, IActionResult? failure) = await ReadOrFailAsync(categoryTask);
        if (failure is not null)
            return failure;

        if (category!.IsArchived)
            return RedirectToPage("./Categories", new { CategoryId });

        CategoryPath = category.Path;
        return await LoadPageAsync(rangesTask, active => Ranges = [.. active.Select(range => range.Range)]);
    }
}

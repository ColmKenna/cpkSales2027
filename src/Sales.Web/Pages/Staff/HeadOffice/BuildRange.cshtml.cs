using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Creates a Range, or adds products to one. The reader filters the catalogue, and every match starts ticked, so
///     that only the exceptions need attention. Only the products ticked on the page are saved.
/// </summary>
public sealed class BuildRangeModel(
    HeadOfficeRangeClient ranges, HeadOfficeCatalogClient catalog) : StaffDataPageModel
{
    /// <summary>A filter as it was when the listed products were found.</summary>
    public sealed class ShownFilter
    {
        [StringLength(CatalogLimits.MaxNameLength)] public string? Search { get; set; }
        public int? BrandId { get; set; }
        public int? SupplierId { get; set; }
        public int? CategoryId { get; set; }

        internal bool IsEmpty =>
            string.IsNullOrWhiteSpace(Search) && BrandId is null && SupplierId is null && CategoryId is null;
    }

    /// <summary>The Range to add to, or null to create one.</summary>
    [BindProperty(SupportsGet = true)] public int? RangeId { get; set; }

    // Not marked as required, because filtering does not need it.
    [BindProperty, StringLength(CatalogLimits.MaxRangeNameLength)] public string? Name { get; set; }

    /// <summary>Words that the products' names and codes contain.</summary>
    [BindProperty, StringLength(CatalogLimits.MaxNameLength)] public string? Search { get; set; }

    [BindProperty] public int? BrandId { get; set; }
    [BindProperty] public int? SupplierId { get; set; }
    [BindProperty] public int? CategoryId { get; set; }

    /// <summary>
    ///     Kept apart from the boxes above, which the reader may have changed without filtering again. A refused save
    ///     then shows the same products with the same ticks.
    /// </summary>
    [BindProperty] public ShownFilter Shown { get; set; } = new();

    [BindProperty] public Guid[] ProductIds { get; set; } = [];

    /// <summary>Shown by the Range's own page, which saving leads to.</summary>
    [TempData] public string? StatusMessage { get; set; }

    /// <summary>The name of the Range to add to.</summary>
    public string? RangeName { get; private set; }

    public SearchChoicesDto Choices { get; private set; } = null!;

    /// <summary>The products to choose from, or null before the first filter.</summary>
    public ProductMatchesDto? Found { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? await LoadAsync(cancellationToken) : BadRequest();

    public async Task<IActionResult> OnPostFilterAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        Shown = new ShownFilter { Search = Search, BrandId = BrandId, SupplierId = SupplierId, CategoryId = CategoryId };
        if (Shown.IsEmpty)
            ModelState.AddModelError(nameof(Search), "Choose a brand, supplier or category, or enter part of a name or code.");
        IActionResult result = await LoadAsync(cancellationToken);
        ProductIds = [.. Found?.Items.Select(match => match.Item.Id) ?? []];
        return result;
    }

    public async Task<IActionResult> OnPostSaveAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || ProductIds.Length > CatalogLimits.MaxRangeSelection)
            return BadRequest();
        if (RangeId is null && string.IsNullOrWhiteSpace(Name))
            ModelState.AddModelError(nameof(Name), "Enter a name.");
        if (ProductIds.Length == 0)
            ModelState.AddModelError(nameof(ProductIds), "Tick at least one product.");
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        return RangeId is { } rangeId
            ? await AddAsync(rangeId, cancellationToken)
            : await CreateAsync(cancellationToken);
    }

    private async Task<IActionResult> CreateAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RangeDto> result = await ReadAccessAsync(ranges.CreateRangeAsync(Name!, ProductIds, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), "An active Range already has this name. Enter another one.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } range)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Created {range.Name} with {ProductCount.Describe(range.ProductCount)}.";
        return RedirectToPage("./RangeDetails", new { rangeId = range.Id });
    }

    private async Task<IActionResult> AddAsync(int rangeId, CancellationToken cancellationToken)
    {
        ApiCallResult<AddedToRangeDto> result = await ReadAccessAsync(
            ranges.AddToRangeAsync(rangeId, ProductIds, cancellationToken));
        if (result.Value is not { } added)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = added.Added == 0
            ? "Nothing was added, because those products are in the Range already."
            : $"Added {ProductCount.Describe(added.Added)} to {added.Name}.";
        return RedirectToPage("./RangeDetails", new { rangeId });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        if (RangeId is { } rangeId)
        {
            ApiCallResult<RangeDetailsDto> range = await ReadAccessAsync(ranges.GetRangeAsync(rangeId, null, cancellationToken));
            if (range.Value is null)
                return StaffAccessFilter.Failure(range.StatusCode);
            if (range.Value.Range.IsArchived)
                return NotFound();
            RangeName = range.Value.Range.Name;
        }

        // Without a filter only the choices are shown. The whole catalogue is never offered already ticked.
        ApiCallResult<FoundProductsDto> result = await ReadAccessAsync(catalog.SearchProductsAsync(
            new ProductSearchDto(
                Shown.Search, Shown.BrandId, Shown.SupplierId, Shown.CategoryId, NotInRangeId: RangeId),
            null,
            Shown.IsEmpty ? 1 : CatalogLimits.MaxRangeSelection,
            cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Choices = result.Value.Choices;
        Found = Shown.IsEmpty ? null : result.Value.Products;
        return Page();
    }
}

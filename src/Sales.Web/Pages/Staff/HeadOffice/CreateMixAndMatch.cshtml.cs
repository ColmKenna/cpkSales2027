using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Creates a Mix and Match promotion. The address says what the customer can choose from, which is a Range, a category
///     or a list of products, and the terms are asked for once that is known.
/// </summary>
public sealed class CreateMixAndMatchModel(
    HeadOfficePromotionClient api, HeadOfficeCatalogClient catalog, HeadOfficeRangeClient ranges)
    : ProductListPromotionFormModel(api, catalog)
{
    [BindProperty(SupportsGet = true)] public int? RangeId { get; set; }
    [BindProperty(SupportsGet = true)] public int? CategoryId { get; set; }

    [BindProperty] public string? Quantity { get; set; }

    /// <summary>What the quantity costs together, as text with a decimal point.</summary>
    [BindProperty] public string? Price { get; set; }

    /// <summary>Names the Range or the category. Null while neither is chosen.</summary>
    public string? SourceText { get; private set; }

    public RangeDto[] Ranges { get; private set; } = [];
    public CategoryMatchDto[] Categories { get; private set; } = [];
    public ProductMatchesDto? Found { get; private set; }

    /// <summary>Whether the page knows what to choose from, and can ask for the terms.</summary>
    public bool HasSource => SourceText is not null ||
        (Chosen.Length >= PromotionRules.MinMixProducts && Array.TrueForAll(Chosen, IsCounted));

    public bool IsFull => Chosen.Length >= PromotionRules.MaxMixProducts;

    public PromotionProductSearch Search => new(
        "./CreateMixAndMatch",
        nameof(Find),
        Find,
        Found,
        RouteWithout(),
        productId => Array.Exists(Chosen, product => product.Id == productId)
            ? null
            : RouteWith([.. Chosen.Select(product => product.Id), productId]));

    /// <summary>The route values for what is chosen, or without one of the products.</summary>
    internal Dictionary<string, string> RouteWithout(Guid? productId = null) =>
        RangeId is { } rangeId ? new() { [nameof(RangeId)] = rangeId.ToString(CultureInfo.InvariantCulture) }
        : CategoryId is { } categoryId ? new() { [nameof(CategoryId)] = categoryId.ToString(CultureInfo.InvariantCulture) }
        : RouteWith([.. Chosen.Select(product => product.Id).Where(id => id != productId)]);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await LoadAsync(cancellationToken);
        if (SourceText is null && Chosen.Length == 0)
            return page is PageResult ? BadRequest() : page;
        if (!HasSource)
        {
            // The page says which product to take out, or that there are too few.
            ErrorMessage = NotCountedMessage;
            return page;
        }

        if (IsOnlySearching())
            return page;

        decimal? quantity = Units.Read(Quantity), price = Units.Read(Price);
        bool isQuantity = quantity is { } many && PromotionRules.IsMixQuantity(many);
        if (!isQuantity)
            ModelState.AddModelError(nameof(Quantity),
                $"Enter a whole number from {PromotionRules.MinMixQuantity} to {PromotionRules.MaxMixQuantity}.");
        if (price is not { } together || !CatalogLimits.IsPrice(together))
            ModelState.AddModelError(nameof(Price), "Enter a price above zero, such as 25.00, with at most two decimal places.");
        if (!ModelState.IsValid)
            return page;

        var mix = new NewMixAndMatchDto(
            Name!,
            (int)quantity!.Value,
            price!.Value,
            RangeId,
            CategoryId,
            [.. Chosen.Select(product => product.Id)],
            Reach.ToDto(),
            AcceptedOverlaps);
        ApiCallResult<AddedPromotionDto> result =
            await ReadAccessAsync(Api.AddMixAndMatchAsync(mix, cancellationToken));
        if (result.StatusCode == HttpStatusCode.BadRequest)
        {
            ModelState.AddModelError(nameof(Price),
                $"Enter less than {mix.Quantity} of the dearest product cost at its Base Price. Otherwise nobody would save.");
            return page;
        }

        return await FinishSaveAsync(result, page, cancellationToken, NotCountedMessage);
    }

    private static readonly string NotCountedMessage =
        $"Nothing was saved. List at least {PromotionRules.MinMixProducts} products, all of them sold as Each.";

    private static bool IsCounted(CatalogItemDto product) => product.Measure.Unit == Units.Each;

    private protected override async Task<IActionResult> LoadOfferAsync(CancellationToken cancellationToken)
    {
        List<Guid>? productIds = ReadProductIds(PromotionRules.MaxMixProducts);
        if (productIds is null ||
            new[] { RangeId is not null, CategoryId is not null, productIds.Count > 0 }.Count(given => given) > 1)
            return BadRequest();

        if (RangeId is not null || productIds.Count == 0 && CategoryId is null)
        {
            ApiCallResult<RangeAvailabilityDto[]> all =
                await ReadAccessAsync(ranges.GetRangesAsync(false, cancellationToken));
            if (all.Value is null)
                return StaffAccessFilter.Failure(all.StatusCode);
            Ranges = [.. all.Value.Select(range => range.Range)];
            if (RangeId is not null)
            {
                SourceText = Array.Find(Ranges, range => range.Id == RangeId)?.Name;
                return SourceText is null ? NotFound() : Page();
            }
        }

        if (CategoryId is { } categoryId)
        {
            ApiCallResult<CategoryPageDto> category =
                await ReadAccessAsync(Catalog.GetCategoryAsync(categoryId, null, cancellationToken));
            if (category.Value is null)
                return StaffAccessFilter.Failure(category.StatusCode);
            if (category.Value.IsArchived)
                return NotFound();
            SourceText = string.Join(" > ", category.Value.Path.Select(step => step.Name));
            return Page();
        }

        if (await LoadProductsAsync(productIds, cancellationToken) is { } failure)
            return failure;

        // The search also lists the categories to choose from, which the page needs until something is chosen.
        bool isSearching = !IsFull && !string.IsNullOrWhiteSpace(Find);
        if (isSearching || Chosen.Length == 0)
        {
            ApiCallResult<FoundProductsDto> matches = await ReadAccessAsync(Catalog.SearchProductsAsync(
                new ProductSearchDto(Find, null, null, null), null, isSearching ? MaxFound : 1, cancellationToken));
            if (matches.Value is null)
                return StaffAccessFilter.Failure(matches.StatusCode);
            Found = isSearching ? matches.Value.Products : null;
            Categories = [.. matches.Value.Choices.Categories.Where(category => !category.IsArchived)];
        }

        return Page();
    }
}

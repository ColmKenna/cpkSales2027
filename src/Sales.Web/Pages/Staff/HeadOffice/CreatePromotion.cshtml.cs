using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>A search for one of a promotion's products.</summary>
/// <param name="Page">The page that searches.</param>
/// <param name="Field">The query parameter for the words to search for.</param>
/// <param name="Text">The words, or null before a search.</param>
/// <param name="Found">Null before a search.</param>
/// <param name="Route">What the address keeps while the reader searches.</param>
/// <param name="Choose">The address values once the reader chooses a product, or null when it is chosen already.</param>
public sealed record PromotionProductSearch(
    string Page,
    string Field,
    string? Text,
    ProductMatchesDto? Found,
    Dictionary<string, string> Route,
    Func<Guid, Dictionary<string, string>?> Choose);

/// <summary>
///     Creates a Buy X Get Y promotion. The address says what was chosen to buy and to get, and the terms are asked for
///     once both are known.
/// </summary>
public sealed class CreatePromotionModel(
    HeadOfficePromotionClient api, HeadOfficeCatalogClient catalog, HeadOfficeRangeClient ranges) : StaffDataPageModel
{
    internal const string Free = "Free";
    internal const string Discounted = "Discounted";

    private const int MaxFound = 20;

    /// <summary>The product to buy. Null while nothing is chosen, or a Range is.</summary>
    [BindProperty(SupportsGet = true)] public Guid? BuyProductId { get; set; }

    /// <summary>The Range to buy from.</summary>
    [BindProperty(SupportsGet = true)] public int? BuyRangeId { get; set; }

    /// <summary>The reward product.</summary>
    [BindProperty(SupportsGet = true)] public Guid? GetProductId { get; set; }

    [BindProperty(SupportsGet = true)] public string? FindBuy { get; set; }
    [BindProperty(SupportsGet = true)] public string? FindGet { get; set; }

    [BindProperty, Required(ErrorMessage = "Enter a name."), StringLength(PromotionRules.MaxNameLength)]
    public string? Name { get; set; }

    /// <summary>Text with a decimal point, whatever the server's language is, as every number here is.</summary>
    [BindProperty] public string? BuyQuantity { get; set; }

    /// <summary>The unit that the form asked for the quantity to buy in.</summary>
    [BindProperty] public string? BuyUnit { get; set; }

    [BindProperty] public string? GetQuantity { get; set; }

    /// <summary>The unit that the form asked for the reward in.</summary>
    [BindProperty] public string? GetUnit { get; set; }

    [BindProperty, AllowedValues(Free, Discounted)] public string Reward { get; set; } = Free;

    /// <summary>What one of the reward costs. A free reward ignores it.</summary>
    [BindProperty] public string? RewardPrice { get; set; }

    /// <summary>Empty without a limit.</summary>
    [BindProperty] public string? MaxRepeats { get; set; }

    /// <summary>Shown by the list of promotions.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    /// <summary>Null while the reader has not chosen a product to buy.</summary>
    public CatalogItemDto? BuyProduct { get; private set; }

    /// <summary>Null while the reader has not chosen a Range to buy from.</summary>
    public RangeDto? BuyRange { get; private set; }

    /// <summary>Null while the reader has not chosen the reward.</summary>
    public CatalogItemDto? GetProduct { get; private set; }

    public RangeDto[] Ranges { get; private set; } = [];
    public ProductMatchesDto? Found { get; private set; }

    public bool HasBuy => BuyProduct is not null || BuyRange is not null;

    /// <summary>What the quantity to buy is in. A Range counts products that are sold as Each.</summary>
    public string UnitToBuy => BuyProduct?.Measure.Unit ?? Units.Each;

    public PromotionProductSearch BuySearch =>
        SearchFor(nameof(FindBuy), FindBuy, RouteFor(buy: false, get: true), nameof(BuyProductId));

    public PromotionProductSearch GetSearch =>
        SearchFor(nameof(FindGet), FindGet, RouteFor(buy: true, get: false), nameof(GetProductId));

    private PromotionProductSearch SearchFor(
        string field, string? text, Dictionary<string, string> route, string chosenField) => new(
        "./CreatePromotion",
        field,
        text,
        Found,
        route,
        productId => new Dictionary<string, string>(route) { [chosenField] = $"{productId}" });

    /// <summary>The route values that keep what was chosen to buy, to get or both.</summary>
    internal Dictionary<string, string> RouteFor(bool buy, bool get)
    {
        var route = new Dictionary<string, string>();
        if (buy && BuyProductId is { } productId)
            route[nameof(BuyProductId)] = $"{productId}";
        if (buy && BuyRangeId is { } rangeId)
            route[nameof(BuyRangeId)] = $"{rangeId}";
        if (get && GetProductId is { } rewardId)
            route[nameof(GetProductId)] = $"{rewardId}";
        return route;
    }

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (BuyProductId is null == BuyRangeId is null || GetProductId is not { } rewardId)
            return BadRequest();

        // What was typed is checked against how the products are sold now.
        IActionResult page = await LoadAsync(cancellationToken);
        if (GetProduct is not { } reward || !HasBuy)
            return page;

        // Numbers for another unit than the form asked for would mean something else.
        if (BuyUnit != UnitToBuy || GetUnit != reward.Measure.Unit)
        {
            ErrorMessage = UnitChangedMessage;
            return page;
        }

        decimal? buy = Units.Read(BuyQuantity), get = Units.Read(GetQuantity), price = null, repeats = null;
        if (buy is not { } toBuy || !Quantities.IsBreak(toBuy, UnitToBuy == Units.Each))
            ModelState.AddModelError(nameof(BuyQuantity), UnitToBuy == Units.Each
                ? $"Enter a whole number from 1 to {CallLimits.MaxOrderQuantity}."
                : $"Enter a number above zero and up to {CallLimits.MaxOrderQuantity}, such as 2.5.");
        if (reward.Measure.FindProblem(get) is { } problem)
            ModelState.AddModelError(nameof(GetQuantity), problem);
        if (Reward == Discounted)
        {
            price = Units.Read(RewardPrice);
            if (price is not { } entered || !CatalogLimits.IsPrice(entered) || entered >= reward.UnitPrice)
                ModelState.AddModelError(nameof(RewardPrice),
                    $"Enter a price above zero and below the Base Price, {reward.PriceText}, with at most two decimal places.");
        }

        if (!string.IsNullOrWhiteSpace(MaxRepeats))
        {
            repeats = Units.Read(MaxRepeats);
            if (repeats is not { } limit || !PromotionRules.IsRepeatLimit(limit))
                ModelState.AddModelError(nameof(MaxRepeats),
                    $"Enter a whole number from 1 to {PromotionRules.MaxRepeats}, or leave it empty.");
        }

        if (!ModelState.IsValid)
            return page;

        ApiCallResult<ChangedPromotionDto> result = await ReadAccessAsync(api.AddPromotionAsync(
            new NewPromotionDto(
                Name!, BuyProductId, BuyRangeId, buy!.Value, UnitToBuy, rewardId, get!.Value, reward.Measure.Unit, price,
                (int?)repeats),
            cancellationToken));
        switch (result.StatusCode)
        {
            case HttpStatusCode.Conflict:
                ModelState.AddModelError(nameof(Name), "A live promotion already has this name.");
                return page;
            case HttpStatusCode.PreconditionFailed:
                ErrorMessage = UnitChangedMessage;
                return await LoadAsync(cancellationToken);
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"{Name!.Trim()} is live.";
        return RedirectToPage("./Promotions");
    }

    private const string UnitChangedMessage =
        "Someone else changed the unit of a product while you had the page open, so nothing was saved. " +
        "Check the quantities in the units shown now.";

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        if (FindBuy?.Length > CatalogLimits.MaxNameLength || FindGet?.Length > CatalogLimits.MaxNameLength ||
            (BuyProductId is not null && BuyRangeId is not null))
            return BadRequest();

        ApiCallResult<RangeAvailabilityDto[]> all = await ReadAccessAsync(ranges.GetRangesAsync(false, cancellationToken));
        if (all.Value is null)
            return StaffAccessFilter.Failure(all.StatusCode);
        Ranges = [.. all.Value.Select(range => range.Range)];
        BuyRange = Array.Find(Ranges, range => range.Id == BuyRangeId);
        if (BuyRangeId is not null && BuyRange is null)
            return NotFound();

        if (BuyProductId is { } buyId)
        {
            ApiCallResult<ProductDetailsDto> product = await catalog.GetProductAsync(buyId, cancellationToken);
            if (product.Value is null)
                return StaffAccessFilter.Failure(product.StatusCode);
            BuyProduct = product.Value.Item;
        }

        if (GetProductId is { } getId)
        {
            ApiCallResult<ProductDetailsDto> product = await catalog.GetProductAsync(getId, cancellationToken);
            if (product.Value is null)
                return StaffAccessFilter.Failure(product.StatusCode);
            GetProduct = product.Value.Item;
        }

        // The page has one search at a time: first for what to buy, and then for the reward.
        string? text = !HasBuy ? FindBuy : GetProduct is null ? FindGet : null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            ApiCallResult<FoundProductsDto> matches = await catalog.SearchProductsAsync(
                new ProductSearchDto(text, null, null, null), null, MaxFound, cancellationToken);
            if (matches.Value is null)
                return StaffAccessFilter.Failure(matches.StatusCode);
            Found = matches.Value.Products;
        }

        return Page();
    }
}

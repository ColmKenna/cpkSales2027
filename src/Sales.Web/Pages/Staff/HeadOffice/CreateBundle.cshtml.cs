using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Creates a Bundle promotion. The address says which products are in it, and the terms are asked for once there are
///     enough of them.
/// </summary>
public sealed class CreateBundleModel(HeadOfficePromotionClient api, HeadOfficeCatalogClient catalog)
    : PageModel
{
    private const int MaxFound = 20;

    /// <summary>A product as the form asked for it.</summary>
    public sealed class BundleItem
    {
        public Guid ProductId { get; set; }

        /// <summary>Text with a decimal point, whatever the server's language is.</summary>
        public string? Quantity { get; set; }

        /// <summary>The unit that the form asked for the quantity in.</summary>
        public string? Unit { get; set; }
    }

    /// <summary>The ids of the products in the bundle, with commas between them.</summary>
    [BindProperty(SupportsGet = true)] public string? Products { get; set; }

    [BindProperty(SupportsGet = true)] public string? Find { get; set; }

    [BindProperty, Required(ErrorMessage = "Enter a name."), StringLength(PromotionRules.MaxNameLength)]
    public string? Name { get; set; }

    [BindProperty] public List<BundleItem> Items { get; set; } = [];

    /// <summary>What one set costs, as text with a decimal point.</summary>
    [BindProperty] public string? Price { get; set; }

    /// <summary>Shown by the list of promotions.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    /// <summary>The products in the bundle, in the order in which they were chosen.</summary>
    public CatalogItemDto[] Chosen { get; private set; } = [];

    public ProductMatchesDto? Found { get; private set; }

    public bool HasEnough => Chosen.Length >= PromotionRules.MinBundleProducts;
    public bool IsFull => Chosen.Length >= PromotionRules.MaxBundleProducts;

    public PromotionProductSearch Search => new(
        "./CreateBundle",
        nameof(Find),
        Find,
        Found,
        RouteWith([.. Chosen.Select(product => product.Id)]),
        productId => Array.Exists(Chosen, product => product.Id == productId)
            ? null
            : RouteWith([.. Chosen.Select(product => product.Id), productId]));

    /// <summary>The route values for these products, or without one of them.</summary>
    internal Dictionary<string, string> RouteWithout(Guid? productId = null) =>
        RouteWith([.. Chosen.Select(product => product.Id).Where(id => id != productId)]);

    /// <summary>What was typed as the quantity of a product, or the least that can be ordered.</summary>
    internal string? QuantityOf(CatalogItemDto product) =>
        Items.Find(item => item.ProductId == product.Id) is { } typed
            ? typed.Quantity
            : Units.Format(product.Measure.Minimum);

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // What was typed is checked against how the products are sold now.
        IActionResult page = await LoadAsync(cancellationToken);
        if (Chosen.Length == 0)
            return page;
        if (!HasEnough || !Items.Select(item => item.ProductId).SequenceEqual(Chosen.Select(product => product.Id)))
            return BadRequest();

        // Numbers for another unit than the form asked for would mean something else.
        if (Items.Zip(Chosen).Any(pair => pair.First.Unit != pair.Second.Measure.Unit))
        {
            ErrorMessage = UnitChangedMessage;
            return page;
        }

        List<NewBundleItemDto> items = [];
        decimal separately = 0m;
        for (int i = 0; i < Chosen.Length; i++)
        {
            CatalogItemDto product = Chosen[i];
            decimal? quantity = Units.Read(Items[i].Quantity);
            if (product.Measure.FindProblem(quantity) is { } problem)
            {
                ModelState.AddModelError($"Items[{i}].Quantity", problem);
                continue;
            }

            items.Add(new NewBundleItemDto(product.Id, quantity!.Value, product.Measure.Unit));
            separately += Quantities.Cost(quantity.Value, product.UnitPrice);
        }

        // Without every quantity there is nothing to compare the price with.
        bool canCompare = items.Count == Chosen.Length;
        if (Units.Read(Price) is not { } price || !CatalogLimits.IsPrice(price))
            ModelState.AddModelError(nameof(Price), "Enter a price above zero, such as 18.00, with at most two decimal places.");
        else if (canCompare && price >= separately)
            ModelState.AddModelError(nameof(Price),
                $"Enter less than {separately:C}, which is what the products cost separately at their Base Prices.");
        else if (ModelState.IsValid)
            return await SaveAsync(new NewBundleDto(Name!, price, [.. items]), page, cancellationToken);

        return page;
    }

    private async Task<IActionResult> SaveAsync(
        NewBundleDto bundle, IActionResult page, CancellationToken cancellationToken)
    {
        ApiCallResult<ChangedPromotionDto> result = await api.AddBundleAsync(bundle, cancellationToken);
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

        StatusMessage = $"{bundle.Name.Trim()} is live.";
        return RedirectToPage("./Promotions");
    }

    private const string UnitChangedMessage =
        "Someone else changed the unit of a product while you had the page open, so nothing was saved. " +
        "Check the quantities in the units shown now.";

    private static Dictionary<string, string> RouteWith(Guid[] productIds) =>
        productIds.Length == 0 ? [] : new() { [nameof(Products)] = string.Join(',', productIds) };

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        List<Guid> productIds = [];
        foreach (string text in (Products ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Guid.TryParse(text, out Guid id) || productIds.Contains(id))
                return BadRequest();
            productIds.Add(id);
        }

        if (productIds.Count > PromotionRules.MaxBundleProducts || Find?.Length > CatalogLimits.MaxNameLength)
            return BadRequest();

        List<CatalogItemDto> chosen = [];
        foreach (Guid id in productIds)
        {
            ApiCallResult<ProductDetailsDto> product = await catalog.GetProductAsync(id, cancellationToken);
            if (product.Value is null)
                return StaffAccessFilter.Failure(product.StatusCode);
            chosen.Add(product.Value.Item);
        }

        Chosen = [.. chosen];
        if (!IsFull && !string.IsNullOrWhiteSpace(Find))
        {
            ApiCallResult<FoundProductsDto> matches = await catalog.SearchProductsAsync(
                new ProductSearchDto(Find, null, null, null), null, MaxFound, cancellationToken);
            if (matches.Value is null)
                return StaffAccessFilter.Failure(matches.StatusCode);
            Found = matches.Value.Products;
        }

        return Page();
    }
}

using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Sets a Price Tier's own prices, for a whole page of products at once. Each found product shows what it costs in
///     the tier now. Only the boxes that the reader changed are saved.
/// </summary>
public sealed class PriceTierProductsModel(
    HeadOfficePriceTierClient api, HeadOfficeCatalogClient catalog) : StaffDataPageModel
{
    /// <summary>A product's boxes as they were typed, with the terms that they started from.</summary>
    public sealed class EnteredTerms
    {
        public Guid ProductId { get; set; }

        /// <summary>The unit that the box asked for the fixed price in.</summary>
        public string? Unit { get; set; }

        public string? FixedPrice { get; set; }
        public string? PercentOff { get; set; }
        public string? SeenFixedPrice { get; set; }
        public string? SeenPercentOff { get; set; }

        /// <summary>Whether the saved fixed price was for another unit, so that its box started empty.</summary>
        public bool IsOutOfUse { get; set; }

        internal bool IsChanged =>
            Differs(FixedPrice, IsOutOfUse ? null : SeenFixedPrice) || Differs(PercentOff, SeenPercentOff);

        private static bool Differs(string? typed, string? seen) =>
            string.IsNullOrWhiteSpace(typed)
                ? !string.IsNullOrEmpty(seen)
                : Units.Read(typed) is not { } number || number != Units.Read(seen);
    }

    [BindProperty(SupportsGet = true)] public int TierId { get; set; }

    /// <summary>Words that the products' names and codes contain.</summary>
    [BindProperty(SupportsGet = true), StringLength(CatalogLimits.MaxNameLength)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)] public int? BrandId { get; set; }

    [BindProperty(SupportsGet = true)] public int? SupplierId { get; set; }

    /// <summary>The category that the products are in or beneath.</summary>
    [BindProperty(SupportsGet = true)] public int? CategoryId { get; set; }

    /// <inheritdoc cref="ProductsModel.IncludeUnavailable" />
    [BindProperty(SupportsGet = true)] public bool IncludeUnavailable { get; set; }

    /// <summary>The SKU of the last product on the page before this one.</summary>
    [BindProperty(SupportsGet = true), StringLength(CatalogLimits.MaxSkuLength)]
    public string? After { get; set; }

    [BindProperty, MaxLength(PriceTierRules.MaxProductsAtOnce)] public List<EnteredTerms> Lines { get; set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public PriceTierDto Tier { get; private set; } = null!;

    public ProductMatchesDto Found { get; private set; } = null!;

    public SearchChoicesDto Choices { get; private set; } = null!;

    /// <summary>What the found products cost in the tier, in the same order as <see cref="Lines" />.</summary>
    public TierPriceDto[] Prices { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? await ShowAsync(null, cancellationToken) : BadRequest();

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // What is typed wrong is kept as text, so anything else that cannot be read was not typed.
        if (!ModelState.IsValid)
            return BadRequest();

        List<TierTermsChangeDto> changes = [];
        bool isWrong = false;
        foreach (EnteredTerms line in Lines.Where(line => line.IsChanged))
        {
            if (FindProblem(line) is not null)
                isWrong = true;
            else
                changes.Add(new TierTermsChangeDto(
                    line.ProductId,
                    new TierTermsDto(Units.Read(line.FixedPrice), Units.Read(line.PercentOff)),
                    line.Unit ?? Units.Each,
                    new TierTermsDto(Units.Read(line.SeenFixedPrice), Units.Read(line.SeenPercentOff))));
        }

        if (isWrong)
            return await ShowAsync("Nothing was saved. Correct what is marked below.", cancellationToken);
        if (changes.Count == 0)
            return await ShowAsync("Nothing was saved, because you changed no price.", cancellationToken);

        ApiCallResult<SavedTierTermsDto> result = await ReadAccessAsync(
            api.SetTermsAsync(TierId, changes, cancellationToken));
        if (result.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed)
        {
            // The boxes start again from what is saved now, so that nobody's price is replaced unseen.
            Lines = [];
            return await ShowAsync(
                result.StatusCode == HttpStatusCode.Conflict
                    ? "Someone else changed prices in this tier while you had the page open, so nothing was saved. " +
                      "These are the prices now. Enter yours again."
                    : "Someone else changed the unit of a product while you had the page open, so nothing was saved. " +
                      "Enter your prices again for the units shown now.",
                cancellationToken);
        }

        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Saved the prices for {ProductCount.Describe(saved.Products)}.";
        return Redirect(LinkTo(After)!);
    }

    /// <summary>The address of a page of the same search.</summary>
    /// <param name="after">The SKU to continue after, or null for the first page.</param>
    public string? LinkTo(string? after) => Url.Page("./PriceTierProducts", new
    {
        TierId, Search, BrandId, SupplierId, CategoryId,
        IncludeUnavailable = IncludeUnavailable ? "true" : null, After = after
    });

    internal static string? Format(decimal? value) => value?.ToString("0.00", CultureInfo.InvariantCulture);

    internal static string FixedPriceField(int index) => Field(index, nameof(EnteredTerms.FixedPrice));

    internal static string PercentOffField(int index) => Field(index, nameof(EnteredTerms.PercentOff));

    private static string Field(int index, string name) =>
        string.Create(CultureInfo.InvariantCulture, $"{nameof(Lines)}[{index}].{name}");

    /// <summary>Says what is wrong with a changed line, and with which of its boxes. Null when it can be saved.</summary>
    private static (string Field, string Text)? FindProblem(EnteredTerms line)
    {
        bool hasPrice = !string.IsNullOrWhiteSpace(line.FixedPrice), hasPercent = !string.IsNullOrWhiteSpace(line.PercentOff);
        if (hasPrice && hasPercent)
            return (nameof(EnteredTerms.FixedPrice), "Enter a fixed price or a % off, not both.");
        if (hasPrice && !(Units.Read(line.FixedPrice) is { } price && CatalogLimits.IsPrice(price)))
            return (nameof(EnteredTerms.FixedPrice), new PriceAttribute().FormatErrorMessage(string.Empty));
        if (hasPercent && !(Units.Read(line.PercentOff) is { } percent && PriceTierRules.IsPercentOff(percent)))
            return (nameof(EnteredTerms.PercentOff),
                "Enter a % from 0 to below 100, with at most two decimal places.");
        return null;
    }

    /// <summary>Finds the products and lines the boxes up with them, keeping what was typed.</summary>
    private async Task<IActionResult> ShowAsync(string? error, CancellationToken cancellationToken)
    {
        ApiCallResult<FoundProductsDto> found = await ReadAccessAsync(catalog.SearchProductsAsync(
            new ProductSearchDto(Search, BrandId, SupplierId, CategoryId, IncludeUnavailable),
            After,
            PriceTierRules.MaxProductsAtOnce,
            cancellationToken));
        if (found.Value is null)
            return StaffAccessFilter.Failure(found.StatusCode);

        (Found, Choices) = (found.Value.Products, found.Value.Choices);
        ApiCallResult<PriceTierPricesDto> prices = await ReadAccessAsync(
            api.GetPricesAsync(TierId, Found.Items.Select(match => match.Item.Id), cancellationToken));
        if (prices.Value is null)
            return StaffAccessFilter.Failure(prices.StatusCode);

        (Tier, Prices) = (prices.Value.Tier, prices.Value.Prices);
        Dictionary<Guid, EnteredTerms> entered = Lines
            .DistinctBy(line => line.ProductId)
            .ToDictionary(line => line.ProductId);
        Lines = [.. Prices.Select(price => entered.GetValueOrDefault(price.Product.Id) ?? Start(price))];
        for (int i = 0; i < Lines.Count; i++)
            if (Lines[i].IsChanged && FindProblem(Lines[i]) is { } problem)
                ModelState.AddModelError(Field(i, problem.Field), problem.Text);

        ErrorMessage = error;
        return Page();
    }

    private static EnteredTerms Start(TierPriceDto price) => new()
    {
        ProductId = price.Product.Id,
        Unit = price.Product.Measure.Unit,
        FixedPrice = price.IsOutOfUse ? null : Format(price.Own.FixedPrice),
        PercentOff = price.Own.PercentOff is { } percent ? Units.Format(percent) : null,
        SeenFixedPrice = Format(price.Own.FixedPrice),
        SeenPercentOff = Format(price.Own.PercentOff),
        IsOutOfUse = price.IsOutOfUse
    };
}

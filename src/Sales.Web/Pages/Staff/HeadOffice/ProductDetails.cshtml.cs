using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     One product, with the forms that change or schedule its base price, set its quantity breaks, say how it is sold, choose its brands,
///     supplier, profile, attributes and restriction group, mark it as Discontinuing, Run-out or Temporarily
///     Unavailable, bring it back once it is retired, add it to Ranges and link its Replacements, and every price it
///     has had.
/// </summary>
public sealed partial class ProductDetailsModel(
    HeadOfficeCatalogClient catalog, HeadOfficeRangeClient ranges) : ReplacementPageModel(catalog)
{
    [BindProperty(SupportsGet = true)] public Guid ProductId { get; set; }

    [BindProperty, Display(Name = "Base price")]
    public decimal? BasePrice { get; set; }

    /// <summary>The day the price starts, or null to change it now.</summary>
    [BindProperty, Display(Name = "Start date")] public DateOnly? StartsOn { get; set; }

    /// <summary>The price that the form showed as current.</summary>
    [BindProperty] public decimal? ReplacesPrice { get; set; }

    /// <summary>The quantity that a new quantity break starts at, as text with a decimal point.</summary>
    [BindProperty] public string? BreakFrom { get; set; }

    /// <summary>The price of a new quantity break.</summary>
    [BindProperty] public decimal? BreakPrice { get; set; }

    /// <summary>The unit that the form showed for a quantity break.</summary>
    [BindProperty] public string? BreakUnit { get; set; }

    /// <summary>How the product is sold.</summary>
    [BindProperty] public MeasureForm Measure { get; set; } = new();

    /// <summary>The product's brands, supplier, profile and attributes.</summary>
    [BindProperty] public ClassificationForm Classification { get; set; } = new();

    /// <summary>The restriction group that the product is in, or null for none.</summary>
    [BindProperty] public int? RestrictionGroupId { get; set; }

    /// <summary>Optional Head Office note when marking the product as Watched.</summary>
    [BindProperty] public string? WatchedNote { get; set; }

    /// <summary>Active, Discontinuing, RunOut or TemporarilyUnavailable.</summary>
    [BindProperty] public string? MarkedAs { get; set; }

    /// <summary>What there was to sell when run-out began, as text with a decimal point.</summary>
    [BindProperty] public string? RunOutQuantity { get; set; }

    /// <summary>The unit that the form asked for the Run-out Quantity in.</summary>
    [BindProperty] public string? RunOutUnit { get; set; }

    /// <summary>Around when a product that is Temporarily Unavailable should be back, or null when nobody knows.</summary>
    [BindProperty, Display(Name = "Expected Back")] public DateOnly? ExpectedBack { get; set; }

    /// <summary>Whether the form showed the product as retired, so that saving it brings the product back.</summary>
    [BindProperty] public bool BringBack { get; set; }

    /// <summary>The Range to add the product to.</summary>
    [BindProperty] public int? RangeId { get; set; }

    /// <summary>What to call a new Range that starts with the product.</summary>
    [BindProperty] public string? NewRangeName { get; set; }

    [TempData] public string? ErrorMessage { get; set; }

    public ProductDetailsDto Product { get; private set; } = null!;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowPageAsync(cancellationToken);

    public async Task<IActionResult> OnPostMeasureAsync(CancellationToken cancellationToken)
    {
        if (Measure.Read(ModelState, nameof(Measure)) is not { } measure)
            return await ShowPageAsync(cancellationToken);

        ApiCallResult<CatalogItemDto> result = await ReadAccessAsync(
            Catalog.SetMeasureAsync(ProductId, measure, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError($"{nameof(Measure)}.{nameof(MeasureForm.Unit)}",
                "This product is in Run-out, and what remains is counted in the unit it has now. " +
                "Mark it as Active or Discontinuing before you change the unit.");
            return await ShowPageAsync(cancellationToken);
        }

        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = saved.Measure.IsEach
            ? $"The product is sold as Each, {saved.Measure.RuleText}. Its base price is {saved.UnitPrice:C} each."
            : $"The product is sold {saved.Measure.RuleText}. Its base price is {saved.PriceText}.";
        return RedirectToPage(new { ProductId });
    }

    public async Task<IActionResult> OnPostClassificationAsync(CancellationToken cancellationToken)
    {
        // A value that cannot be read must not pass for "None", which would remove what is saved.
        if (HasErrorsIn(nameof(Classification)))
            return BadRequest();

        const string alternatives = $"{nameof(Classification)}.{nameof(ClassificationForm.AlternativeBrandIds)}";
        if (BrandRules.FindProblem(Classification.PrimaryBrandId, Classification.AlternativeBrandIds) is { } problem)
        {
            ModelState.AddModelError(alternatives, problem);
            return await ShowPageAsync(cancellationToken);
        }

        ApiCallResult<ProductClassificationDto> result = await ReadAccessAsync(
            Catalog.SetClassificationAsync(ProductId, Classification.ToDto(), cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "Something you chose has just been archived or deleted, so nothing was saved. Choose again.";
            return RedirectToPage(new { ProductId });
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = "The product details are saved.";
        return RedirectToPage(new { ProductId });
    }

    public async Task<IActionResult> OnPostRestrictionGroupAsync(CancellationToken cancellationToken)
    {
        // A value that cannot be read must not pass for "None", which would lift the restriction.
        if (ModelState.GetFieldValidationState(nameof(RestrictionGroupId)) == ModelValidationState.Invalid)
            return BadRequest();

        ApiCallResult<ProductRestrictionDto> result = await ReadAccessAsync(
            Catalog.SetRestrictionGroupAsync(ProductId, RestrictionGroupId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(RestrictionGroupId),
                "Someone else has just archived or deleted that group, so nothing was saved. Choose another one.");
            return await ShowPageAsync(cancellationToken);
        }

        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = saved.RestrictionGroupId is null
            ? "The product is not in a restriction group."
            : "The restriction group is saved.";
        return RedirectToPage(new { ProductId });
    }

    public async Task<IActionResult> OnPostAddToRangeAsync(CancellationToken cancellationToken)
    {
        if (ModelState.GetFieldValidationState(nameof(RangeId)) == ModelValidationState.Invalid)
            return BadRequest();

        if (RangeId is not { } rangeId)
        {
            ModelState.AddModelError(nameof(RangeId), "Choose a Range.");
            return await ShowPageAsync(cancellationToken);
        }

        ApiCallResult<AddedToRangeDto> result = await ReadAccessAsync(
            ranges.AddToRangeAsync(rangeId, [ProductId], cancellationToken));
        if (result.StatusCode == HttpStatusCode.NotFound)
        {
            ModelState.AddModelError(nameof(RangeId),
                "That Range is no longer active, so nothing was saved. Choose another one.");
            return await ShowPageAsync(cancellationToken);
        }

        if (result.Value is not { } added)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = added.Added == 0
            ? $"The product is in {added.Name} already."
            : $"Added the product to {added.Name}.";
        return RedirectToPage(new { ProductId });
    }

    public async Task<IActionResult> OnPostCreateRangeAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(NewRangeName) || NewRangeName.Length > CatalogLimits.MaxRangeNameLength)
        {
            ModelState.AddModelError(nameof(NewRangeName),
                $"Enter a name of up to {CatalogLimits.MaxRangeNameLength} characters.");
            return await ShowPageAsync(cancellationToken);
        }

        ApiCallResult<RangeDto> result = await ReadAccessAsync(
            ranges.CreateRangeAsync(NewRangeName, [ProductId], cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(NewRangeName),
                "An active Range already has this name. Enter another one, or add the product to that Range instead.");
            return await ShowPageAsync(cancellationToken);
        }

        if (result.Value is not { } range)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Created {range.Name} with this product in it.";
        return RedirectToPage(new { ProductId });
    }

    internal static string FormatDay(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    protected override async Task<IActionResult> ShowPageAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<ProductDetailsDto> result = await ReadAccessAsync(Catalog.GetProductAsync(ProductId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Product = result.Value;
        RestrictionGroupId = Product.RestrictionGroupId;
        if (ModelState.GetFieldValidationState(nameof(WatchedNote)) != ModelValidationState.Invalid)
            WatchedNote = Product.WatchedNote;

        // What was typed stays only when it has to be corrected.
        if (ModelState.GetFieldValidationState(nameof(RunOutQuantity)) != ModelValidationState.Invalid &&
            ModelState.GetFieldValidationState(nameof(ExpectedBack)) != ModelValidationState.Invalid)
        {
            MarkedAs = Product.MarkedAs;
            RunOutQuantity = Product.RunOut is { } runOut ? Units.Format(runOut.Quantity) : null;
            ExpectedBack = Product.ExpectedBack?.Day;
        }

        if (!HasErrorsIn(nameof(Measure)))
            Measure = MeasureForm.For(Product.Item.Measure);
        if (!HasErrorsIn(nameof(Classification)))
            Classification = ClassificationForm.For(Product.Classification);
        return await ShowWithPickerAsync(cancellationToken);
    }

    private bool HasErrorsIn(string field) =>
        ModelState.GetFieldValidationState(field) == ModelValidationState.Invalid;
}

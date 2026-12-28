using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>Who a new promotion is for and on which days, as the form asked for it.</summary>
public sealed class PromotionReachForm
{
    internal const string Everyone = "Everyone";
    internal const string PriceTiers = "PriceTiers";
    internal const string Customers = "Customers";

    [AllowedValues(Everyone, PriceTiers, Customers)] public string Audience { get; set; } = Everyone;

    /// <summary>Counts only when the audience is <see cref="PriceTiers" />.</summary>
    public int[] TierIds { get; set; } = [];

    /// <summary>Counts only when the audience is <see cref="Customers" />.</summary>
    public int[] CustomerIds { get; set; } = [];

    /// <summary>Part of the name of the Customers to look for.</summary>
    public string? FindCustomer { get; set; }

    /// <summary>Empty to start now.</summary>
    public DateOnly? StartsOn { get; set; }

    /// <summary>Empty to run until Head Office ends it.</summary>
    public DateOnly? EndsOn { get; set; }

    internal PromotionReachDto ToDto() => new(
        StartsOn,
        EndsOn,
        Audience == PriceTiers ? [.. TierIds.Distinct()] : [],
        Audience == Customers ? [.. CustomerIds.Distinct()] : []);
}

/// <summary>What <c>_PromotionReach</c> shows.</summary>
public sealed record PromotionReachFields(PromotionReachForm Form, AudienceChoicesDto Choices);

/// <summary>What <c>_PromotionSubmit</c> shows.</summary>
public sealed record PromotionSubmit(string Label, PromotionOverlapDto[] Overlaps);

/// <summary>A page that creates one kind of promotion. They all ask for a name, an audience and days.</summary>
public abstract class PromotionFormModel(HeadOfficePromotionClient api) : StaffDataPageModel
{
    /// <summary>The button that looks for Customers. The others create the promotion.</summary>
    internal const string FindCustomers = "FindCustomers";

    /// <summary>The button that creates the promotion although others beat it.</summary>
    internal const string CreateAnyway = "CreateAnyway";

    /// <summary>How many Customers one search adds to the form at most.</summary>
    private const int MaxCustomersFound = 20;

    private protected const int MaxFound = 20;

    private protected const string UnitChangedMessage =
        "Someone else changed the unit of a product while you had the page open, so nothing was saved. " +
        "Check the quantities in the units shown now.";

    public string? ErrorMessage { get; private protected set; }

    private protected HeadOfficePromotionClient Api { get; } = api;

    [BindProperty, Required(ErrorMessage = "Enter a name."), StringLength(PromotionRules.MaxNameLength)]
    public string? Name { get; set; }

    [BindProperty] public PromotionReachForm Reach { get; set; } = new();

    /// <summary>The button that was chosen.</summary>
    [BindProperty] public string? Step { get; set; }

    /// <summary>
    ///     The promotions that the page said beat this one. They count only with <see cref="CreateAnyway" />, because the
    ///     reader may have changed the offer since.
    /// </summary>
    [BindProperty] public int[] SeenOverlaps { get; set; } = [];

    private protected int[] AcceptedOverlaps => Step == CreateAnyway ? SeenOverlaps : [];

    /// <summary>The promotions that beat this one, so that it was not created yet.</summary>
    public PromotionOverlapDto[] Overlaps { get; private set; } = [];

    /// <summary>Shown by the list of promotions.</summary>
    [TempData] public string? StatusMessage { get; set; }

    /// <summary>What the page shows to choose who the promotion is for. Null until the page has loaded.</summary>
    public PromotionReachFields? ReachFields { get; private set; }

    /// <summary>
    ///     Whether the reader only looks for Customers. Enter sends the first button of the form, which is the search, so
    ///     without anything to look for it means the same as the last one.
    /// </summary>
    private bool IsSearch => Step == FindCustomers && Reach.Audience == PromotionReachForm.Customers &&
        !string.IsNullOrWhiteSpace(Reach.FindCustomer);

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    /// <summary>Loads the page. Reading who the promotion can be for comes first, because it also checks access.</summary>
    private protected async Task<IActionResult> LoadAsync(CancellationToken cancellationToken) =>
        await LoadReachAsync(cancellationToken) ?? await LoadOfferAsync(cancellationToken);

    /// <summary>Loads what the reader has chosen for the offer so far.</summary>
    private protected abstract Task<IActionResult> LoadOfferAsync(CancellationToken cancellationToken);

    /// <summary>Returns the failure, or null.</summary>
    private async Task<IActionResult?> LoadReachAsync(CancellationToken cancellationToken)
    {
        if (Reach.FindCustomer?.Length > CustomerDirectory.MaxNameLength ||
            Reach.CustomerIds.Length > PromotionRules.MaxCustomers + MaxCustomersFound)
            return BadRequest();

        ApiCallResult<AudienceChoicesDto> choices = await ReadAccessAsync(Api.GetAudienceChoicesAsync(
            Reach.FindCustomer, Reach.CustomerIds.Take(PromotionRules.MaxCustomers), cancellationToken));
        if (choices.Value is null)
            return StaffAccessFilter.Failure(choices.StatusCode);

        ReachFields = new PromotionReachFields(Reach, choices.Value);
        return null;
    }

    /// <summary>
    ///     Handles a search for Customers, and otherwise checks who the promotion is for and when. Call it once the page has
    ///     loaded and before checking the offer.
    /// </summary>
    /// <returns>Whether the reader only searched, so that the page is all they get.</returns>
    private protected bool IsOnlySearching()
    {
        if (IsSearch)
        {
            // The rest of the form need not be right yet.
            ModelState.Clear();
            return true;
        }

        if (Reach.Audience == PromotionReachForm.PriceTiers && Reach.TierIds.Length == 0)
            AddError(nameof(Reach.TierIds), "Choose at least one Price Tier.");
        if (Reach.Audience == PromotionReachForm.Customers && Reach.CustomerIds.Length == 0)
            AddError(nameof(Reach.CustomerIds), "Find and choose at least one Customer.");
        else if (Reach.Audience == PromotionReachForm.Customers && Reach.CustomerIds.Length > PromotionRules.MaxCustomers)
            AddError(nameof(Reach.CustomerIds),
                $"Choose up to {PromotionRules.MaxCustomers} Customers. For more, give them a Price Tier.");

        DateOnly today = ReachFields!.Choices.Today;
        if (PromotionRules.FindStartProblem(Reach.StartsOn, today) is { } startProblem)
            AddError(nameof(Reach.StartsOn), startProblem);
        if (PromotionRules.FindEndProblem(Reach.StartsOn, Reach.EndsOn, today) is { } endProblem)
            AddError(nameof(Reach.EndsOn), endProblem);
        return false;

        void AddError(string field, string message) => ModelState.AddModelError($"{nameof(Reach)}.{field}", message);
    }

    private protected async Task<IActionResult> FinishSaveAsync(
        ApiCallResult<AddedPromotionDto> result, IActionResult page, CancellationToken cancellationToken,
        string? changedMessage = null)
    {
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), "A live or scheduled promotion already has this name.");
            return page;
        }

        if (result.StatusCode == HttpStatusCode.PreconditionFailed && changedMessage is not null)
        {
            ErrorMessage = changedMessage;
            return await LoadAsync(cancellationToken);
        }

        return result.Value is null ? StaffAccessFilter.Failure(result.StatusCode) : ShowResult(result.Value);
    }

    /// <summary>
    ///     Goes to the list of promotions, which says that this one was created. When others beat it, it shows those
    ///     on the page instead, which must have loaded.
    /// </summary>
    private IActionResult ShowResult(AddedPromotionDto result)
    {
        if (result.Id is null)
        {
            Overlaps = result.Overlaps;
            return Page();
        }

        if (Reach.StartsOn is { } day && day > ReachFields!.Choices.Today)
        {
            StatusMessage = $"{Name!.Trim()} starts on {PromotionDto.FormatDay(day)}.";
            return RedirectToPage("./Promotions", new { status = PromotionStatusNames.Scheduled });
        }

        StatusMessage = $"{Name!.Trim()} is live.";
        return RedirectToPage("./Promotions");
    }
}

/// <summary>Promotions whose address can list products in the order they were selected.</summary>
public abstract class ProductListPromotionFormModel(HeadOfficePromotionClient api, HeadOfficeCatalogClient catalog)
    : PromotionFormModel(api)
{
    [BindProperty(SupportsGet = true)] public string? Products { get; set; }
    [BindProperty(SupportsGet = true)] public string? Find { get; set; }

    public CatalogItemDto[] Chosen { get; private set; } = [];

    private protected HeadOfficeCatalogClient Catalog { get; } = catalog;

    private protected static Dictionary<string, string> RouteWith(Guid[] productIds) =>
        productIds.Length == 0 ? [] : new() { [nameof(Products)] = string.Join(',', productIds) };

    private protected List<Guid>? ReadProductIds(int maximum)
    {
        if (Find?.Length > CatalogLimits.MaxNameLength)
            return null;

        HashSet<Guid> seen = [];
        List<Guid> ids = [];
        foreach (string text in (Products ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (ids.Count == maximum || !Guid.TryParse(text, out Guid id) || !seen.Add(id))
                return null;
            ids.Add(id);
        }

        return ids;
    }

    private protected async Task<IActionResult?> LoadProductsAsync(List<Guid> ids, CancellationToken cancellationToken)
    {
        List<CatalogItemDto> chosen = [];
        // Bound outstanding requests and keep the submitted order, including for errors.
        foreach (Guid[] batch in ids.Chunk(6))
        {
            var results = await Task.WhenAll(batch.Select(id => Catalog.GetProductAsync(id, cancellationToken)));
            foreach (var product in results)
            {
                RecordAccess(product);
                if (product.Value is null)
                    return StaffAccessFilter.Failure(product.StatusCode);
                chosen.Add(product.Value.Item);
            }
        }

        Chosen = [.. chosen];
        return null;
    }
}

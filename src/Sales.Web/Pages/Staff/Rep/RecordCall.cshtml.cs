using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>
///     Records a call at one location. Nothing is stored until the call is saved: every button sends the whole
///     form, and the page shows it again. An in-person call is saved only after the rep has seen its summary.
/// </summary>
public sealed class RecordCallModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    public const string InPerson = "InPerson";
    public const string Phone = "Phone";

    /// <summary>What the rep's button says about a product that they add.</summary>
    public enum Mention
    {
        Low,
        Out,
        Count
    }

    /// <summary>A product on the call. Count is the text as typed, so that a mistake can be shown again.</summary>
    public sealed class StockLine
    {
        public Guid ProductId { get; set; }
        public bool IsLow { get; set; }
        public string? Count { get; set; }

        /// <summary>
        ///     Whether the page put it on the call for the rep to count. A phone call leaves out the ones that the
        ///     rep said nothing about.
        /// </summary>
        public bool IsSuggested { get; set; }

        /// <summary>Whether the rep has said nothing about it, which an in-person call saves as Not checked.</summary>
        internal bool IsBlank => !IsLow && string.IsNullOrWhiteSpace(Count);

        internal bool IsOnlySuggested => IsSuggested && IsBlank;
    }

    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }

    /// <summary>Stays the same however often the form is sent, so that the call is recorded once.</summary>
    [BindProperty] public Guid SubmissionId { get; set; }

    [BindProperty] public string? Channel { get; set; }

    // The browser counts a line break as one character but sends two.
    [BindProperty] public string? PitchNotes { get; set => field = value?.ReplaceLineEndings("\n"); }

    [BindProperty] public List<StockLine> Stock { get; set; } = [];

    [BindProperty] public string? ProductSearch { get; set; }

    [BindProperty] public int? ProductCategoryId { get; set; }

    /// <summary>How many pages of the products found are shown.</summary>
    [BindProperty] public int ProductPages { get; set => field = Math.Clamp(value, 1, CallLimits.MaxProductPages); } = 1;

    /// <summary>Shown on the location's page, which reads the same entry.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    /// <summary>Whether this form's call was saved before with other content, so that it can never be saved again.</summary>
    public bool IsSavedAlready { get; private set; }

    /// <summary>Whether the page shows the summary of an in-person call instead of the form.</summary>
    public bool IsReview { get; private set; }

    public RepLocationDto Hub { get; private set; } = null!;

    /// <summary>When the location last had a stock check, or null when it never did.</summary>
    public DateTimeOffset? LastCheckedAt { get; private set; }

    /// <summary>Why each product was suggested. It includes products that the rep has removed from the list.</summary>
    public Dictionary<Guid, SuggestedProductDto> Suggested { get; private set; } = [];

    public RepCategoryDto[] Categories { get; private set; } = [];

    /// <summary>What the search found, or null when nothing was searched for.</summary>
    public RepProductMatchesDto? Found { get; private set; }

    /// <summary>The products on the call that the rep may see now.</summary>
    public Dictionary<Guid, RepProductDto> Products { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        SubmissionId = Guid.CreateVersion7();
        IActionResult page = await ShowAsync(cancellationToken);

        // The location's own page explains why a former owner cannot record anything.
        return Hub is { IsAssigned: false } ? RedirectToPage("./LocationHub", new { LocationId }) : page;
    }

    /// <summary>Saves the call, or shows the summary first when it was in person and has not been confirmed.</summary>
    public async Task<IActionResult> OnPostAsync(bool confirmed, CancellationToken cancellationToken)
    {
        // Every field is text that Validate checks, so only a form that this page did not make fails to bind.
        if (!ModelState.IsValid || SubmissionId == Guid.Empty)
            return BadRequest();

        Validate();
        if (!ModelState.IsValid)
        {
            ErrorMessage = "The Call is not saved yet. Correct what is marked below.";
            return await ShowAsync(cancellationToken);
        }

        if (Channel == InPerson && !confirmed)
        {
            IsReview = true;
            return await ShowAsync(cancellationToken);
        }

        ApiCallResult<SavedCallDto> result = await ReadAccessAsync(api.SaveCallAsync(
            LocationId,
            new SaveCallDto(
                SubmissionId,
                Channel!,
                PitchNotes,
                [.. Recorded.Select(line => new StockEntryDto(line.ProductId, ReadCount(line), line.IsLow))]),
            cancellationToken));
        if (result.Value is { } saved)
        {
            StatusMessage = $"{RecordedActivityDto.DescribeCall(saved.Channel)} saved.";
            return RedirectToPage("./LocationHub", new { LocationId });
        }

        switch (result.StatusCode)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest:
                return StaffAccessFilter.Failure(result.StatusCode);
            case HttpStatusCode.NotFound:
                // Showing the page again says that the location is no longer the rep's.
                break;
            case HttpStatusCode.Conflict:
                IsSavedAlready = true;
                ErrorMessage = "This Call was saved already, and what you changed since was not.";
                break;
            case HttpStatusCode.UnprocessableEntity:
                ErrorMessage = "The Call is not saved yet. Remove the products that are no longer available to you.";
                break;
            default:
                ErrorMessage = "Saving did not finish. Choose Save Call to try again. It will be recorded only once.";
                break;
        }

        return await ShowAsync(cancellationToken);
    }

    /// <summary>Shows the form again: to search for products, or to change a call after its summary.</summary>
    public Task<IActionResult> OnPostEditAsync(CancellationToken cancellationToken)
    {
        ProductPages = 1;
        return ShowAsync(cancellationToken);
    }

    public Task<IActionResult> OnPostMoreAsync(CancellationToken cancellationToken)
    {
        ProductPages++;
        return ShowAsync(cancellationToken);
    }

    /// <summary>Puts a product on the call, or changes it when it is there already.</summary>
    public Task<IActionResult> OnPostAddAsync(Guid productId, Mention mention, CancellationToken cancellationToken)
    {
        StockLine? line = Stock.Find(l => l.ProductId == productId);

        // A phone call does not show or save the suggestions, so they must not take the place of a product.
        if (line is null && Channel == Phone && Stock.Count == CallLimits.MaxStockLines &&
            Stock.FindLast(l => l.IsOnlySuggested) is { } unused)
            Stock.Remove(unused);
        if (line is null && Stock.Count == CallLimits.MaxStockLines)
        {
            ErrorMessage = $"A Call can have up to {CallLimits.MaxStockLines} products.";
            return ShowAsync(cancellationToken);
        }

        if (line is null)
            Stock.Add(line = new StockLine { ProductId = productId });
        line.IsSuggested = false;
        line.IsLow |= mention is Mention.Low or Mention.Out;
        if (mention == Mention.Out)
            line.Count = "0";

        return ShowAsync(cancellationToken);
    }

    public Task<IActionResult> OnPostRemoveAsync(Guid productId, CancellationToken cancellationToken)
    {
        Stock.RemoveAll(line => line.ProductId == productId);
        return ShowAsync(cancellationToken);
    }

    internal static string CountField(int index) => $"{nameof(Stock)}[{index}].{nameof(StockLine.Count)}";

    /// <summary>The lines that saving the call would keep.</summary>
    private IEnumerable<StockLine> Recorded =>
        Channel == Phone ? Stock.Where(line => !line.IsOnlySuggested) : Stock;

    private void Validate()
    {
        if (Channel is not (InPerson or Phone))
            ModelState.AddModelError(nameof(Channel), "Choose In person or Phone.");

        if (PitchNotes?.Trim().Length > CallLimits.MaxPitchNotesLength)
            ModelState.AddModelError(
                nameof(PitchNotes), $"Enter up to {CallLimits.MaxPitchNotesLength} characters.");
        else if (string.IsNullOrWhiteSpace(PitchNotes) &&
                 (Channel == InPerson ? Stock.All(line => line.IsBlank) : !Recorded.Any()))
            ModelState.AddModelError(
                nameof(PitchNotes),
                Channel == InPerson
                    ? "Enter pitch notes, or count a product or tick Low."
                    : "Enter pitch notes or add a product.");

        for (int i = 0; i < Stock.Count; i++)
        {
            if (FindCountProblem(Stock[i]) is { } problem)
                ModelState.AddModelError(CountField(i), problem);
        }
    }

    private string? FindCountProblem(StockLine line)
    {
        if (string.IsNullOrWhiteSpace(line.Count))
            return Channel == Phone && line is { IsBlank: true, IsSuggested: false } ? "Enter a count or tick Low." : null;
        if (ReadCount(line) is not null)
            return null;
        return line.Count.TrimStart().StartsWith('-') ? "Enter 0 or more" : "Enter a whole number";
    }

    // Products are sold in whole units, so a count is a whole number.
    internal static int? ReadCount(StockLine line) =>
        int.TryParse(line.Count, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
            CultureInfo.InvariantCulture, out int count)
            ? count
            : null;

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepLocationDto> hub = await ReadAccessAsync(
            api.GetRepLocationAsync(LocationId, cancellationToken));
        if (hub.Value is null)
            return StaffAccessFilter.Failure(hub.StatusCode);
        Hub = hub.Value;

        if (!IsReview && Hub.IsAssigned)
        {
            ApiCallResult<SuggestedStockDto> suggested = await api.GetSuggestedStockAsync(LocationId, cancellationToken);
            if (suggested.Value is null)
                return StaffAccessFilter.Failure(suggested.StatusCode);
            LastCheckedAt = suggested.Value.LastCheckedAt;
            Suggested = suggested.Value.Items.ToDictionary(product => product.Id);

            // Only a new form starts with the list. After that, the form says what the rep has kept.
            if (HttpMethods.IsGet(Request.Method))
                Stock = [.. suggested.Value.Items.Select(p => new StockLine { ProductId = p.Id, IsSuggested = true })];
        }

        if (Stock.Count > 0)
        {
            ApiCallResult<RepProductDto[]> products = await api.GetRepProductsAsync(
                Stock.Select(line => line.ProductId), cancellationToken);
            if (products.Value is null)
                return StaffAccessFilter.Failure(products.StatusCode);
            Products = products.Value.ToDictionary(product => product.Id);
        }

        if (!IsReview)
        {
            ApiCallResult<RepCategoryDto[]> categories = await api.GetRepCategoriesAsync(cancellationToken);
            if (categories.Value is null)
                return StaffAccessFilter.Failure(categories.StatusCode);
            Categories = categories.Value;
        }

        if (!IsReview && (!string.IsNullOrWhiteSpace(ProductSearch) || ProductCategoryId is not null))
        {
            ApiCallResult<RepProductMatchesDto> found = await api.FindRepProductsAsync(
                ProductSearch, ProductCategoryId, ProductPages, cancellationToken);
            if (found.Value is null)
                return StaffAccessFilter.Failure(found.StatusCode);
            Found = found.Value;
        }

        // The fields must show the lines as they are now, not as they were sent. Only the errors are kept.
        foreach ((string key, var entry) in ModelState.ToArray())
        {
            if (entry!.Errors.Count == 0)
                ModelState.Remove(key);
        }

        return Page();
    }
}

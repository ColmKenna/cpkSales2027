using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What a page calls its competitor notes.</summary>
/// <param name="Add">The button that adds a note.</param>
/// <param name="Full">Shown instead of the button when there can be no more.</param>
/// <param name="Likely">The heading of the products that the popover offers before the rep searches.</param>
public sealed record CompetitorNoteWording(string Title, string Hint, string Add, string Full, string Likely);

/// <summary>
///     A form with notes about what a shop sells, each linked to nothing, to products, to a Range or to a category. Nothing is
///     stored until the form is saved: every button sends the whole form, and the page shows it again. The page shows
///     them with <c>_CompetitorNotes</c>, and with <c>_NoteProducts</c> while <see cref="Picker" /> is set.
/// </summary>
public abstract class CompetitorNotePageModel : StaffDataPageModel
{
    /// <summary>What the rep noticed about competitors. It keeps only what its link uses.</summary>
    public sealed class CompetitorNote
    {
        // The browser counts a line break as one character but sends two.
        public string? Text { get; set => field = CallFormHelpers.NormalizeLineEndings(value); }

        public CompetitorNoteLink Link { get; set; }
        public List<Guid> ProductIds { get; set; } = [];
        public int? CategoryId { get; set; }
        public int? RangeId { get; set; }

        internal bool HasLinked => ProductIds.Count > 0 || CategoryId is not null || RangeId is not null;

        /// <summary>What another kind of link would clear, such as "the 2 products".</summary>
        internal string LinkedText => Link switch
        {
            CompetitorNoteLink.Category => "the category",
            CompetitorNoteLink.Range => "the Range",
            _ => ProductIds.Count == 1 ? "the product" : $"the {ProductIds.Count} products"
        };
    }

    [BindProperty] public List<CompetitorNote> CompetitorNotes { get; set; } = [];

    /// <summary>What the rep searched for in the popover that links products to a competitor note.</summary>
    [BindProperty] public string? NoteProductSearch { get; set; }

    /// <summary>The popover that links products to a competitor note, or null when it is closed.</summary>
    public NoteProductPicker? Picker { get; private set; }

    /// <summary>
    ///     The note, by its index, whose link the rep is changing, and to what. The page asks first, because that clears what the
    ///     note is linked to now.
    /// </summary>
    public (int Note, CompetitorNoteLink Link)? Relinking { get; private set; }

    /// <summary>The categories with products that the rep may see.</summary>
    public RepCategoryDto[] Categories { get; private protected set; } = [];

    /// <summary>
    ///     The active Ranges with products that the rep may see. Empty while no note is linked to a Range, because only
    ///     those need them.
    /// </summary>
    public RepRangeDto[] NoteRanges { get; private set; } = [];

    /// <summary>The products on the form that the rep may see now.</summary>
    public Dictionary<Guid, RepProductDto> Products { get; private protected set; } = [];

    public abstract CompetitorNoteWording Wording { get; }

    /// <summary>What the page's address needs to come back to the same form.</summary>
    public abstract IDictionary<string, string> FormRoute { get; }

    private protected abstract RepClient Api { get; }

    /// <summary>The location whose prices the products have, or null when the page has none.</summary>
    private protected virtual int? PricedLocationId => null;

    /// <summary>The products that the popover offers before the rep searches.</summary>
    private protected virtual IEnumerable<Guid> LikelyNoteProducts => [];

    /// <summary>Reads what the page shows, which includes the notes' products, categories and Ranges.</summary>
    private protected abstract Task<IActionResult> ShowPageAsync(CancellationToken cancellationToken);

    public Task<IActionResult> OnPostAddNoteAsync(CancellationToken cancellationToken)
    {
        if (CompetitorNotes.Count < CallLimits.MaxCompetitorNotes)
            CompetitorNotes.Add(new CompetitorNote());
        return ShowPageAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostRemoveNoteAsync(int note, CancellationToken cancellationToken)
    {
        if (!HasNote(note))
            return BadRequest();

        CompetitorNotes.RemoveAt(note);
        return await ShowPageAsync(cancellationToken);
    }

    /// <summary>Changes what a note is linked to. Unless clear is set, the page asks before anything is lost.</summary>
    public async Task<IActionResult> OnPostLinkNoteAsync(
        int note, CompetitorNoteLink link, bool clear, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || !HasNote(note))
            return BadRequest();

        CompetitorNote linked = CompetitorNotes[note];
        if (linked.Link == link)
            return await ShowPageAsync(cancellationToken);
        if (linked.HasLinked && !clear)
        {
            Relinking = (note, link);
            return await ShowPageAsync(cancellationToken);
        }

        linked.Link = link;
        linked.ProductIds = [];
        linked.CategoryId = null;
        linked.RangeId = null;
        return link == CompetitorNoteLink.Products
            ? await PickAsync(note, null, cancellationToken)
            : await ShowPageAsync(cancellationToken);
    }

    /// <summary>Opens the popover that links products to a note, or searches in it.</summary>
    public Task<IActionResult> OnPostPickProductsAsync(int note, CancellationToken cancellationToken) =>
        PickAsync(note, null, cancellationToken);

    /// <summary>Links a product to a note, and leaves the popover open for the next one.</summary>
    public Task<IActionResult> OnPostAddNoteProductAsync(int note, Guid productId, CancellationToken cancellationToken)
    {
        string? problem = null;
        if (HasNote(note) && !CompetitorNotes[note].ProductIds.Contains(productId))
        {
            if (CompetitorNotes[note].ProductIds.Count < CallLimits.MaxCompetitorNoteProducts)
                CompetitorNotes[note].ProductIds.Add(productId);
            else
                problem = $"A note can have up to {CallLimits.MaxCompetitorNoteProducts} products.";
        }

        return PickAsync(note, problem, cancellationToken);
    }

    public async Task<IActionResult> OnPostRemoveNoteProductAsync(
        int note, Guid productId, CancellationToken cancellationToken)
    {
        if (!HasNote(note))
            return BadRequest();

        CompetitorNotes[note].ProductIds.Remove(productId);
        return await ShowPageAsync(cancellationToken);
    }

    internal static string NoteField(int index, string field) => $"{nameof(CompetitorNotes)}[{index}].{field}";

    /// <summary>What a note is linked to, or null when it is linked to nothing.</summary>
    internal string? DescribeLink(CompetitorNote note) => note.Link switch
    {
        CompetitorNoteLink.Products => "Products: " + string.Join(", ", note.ProductIds.Select(
            id => Products.GetValueOrDefault(id)?.Name ?? "Unavailable product")),
        CompetitorNoteLink.Category => "Category: " + (Array.Find(Categories, c => c.Id == note.CategoryId) is { } category
            ? string.Join(" > ", category.Path)
            : "No longer available to you"),
        CompetitorNoteLink.Range => "Range: " +
            (Array.Find(NoteRanges, r => r.Id == note.RangeId)?.Name ?? "No longer available to you"),
        _ => null
    };

    /// <summary>The notes as the API takes them.</summary>
    private protected CompetitorNoteEntryDto[] NoteEntries =>
    [
        .. CompetitorNotes.Select(note => new CompetitorNoteEntryDto(
            note.Text, note.Link, [.. note.ProductIds], note.CategoryId, note.RangeId))
    ];

    private protected void ValidateNotes()
    {
        for (int i = 0; i < CompetitorNotes.Count; i++)
        {
            CompetitorNote note = CompetitorNotes[i];
            if (CallValidation.NoteProblem(note.Text, "Enter the note or remove it.") is { } problem)
                ModelState.AddModelError(NoteField(i, nameof(note.Text)), problem);
            if (note is { Link: CompetitorNoteLink.Products, ProductIds.Count: 0 })
                ModelState.AddModelError(NoteField(i, nameof(note.ProductIds)), "Add a product, or link the note to None.");
            if (note is { Link: CompetitorNoteLink.Category, CategoryId: null })
                ModelState.AddModelError(
                    NoteField(i, nameof(note.CategoryId)), "Choose a category, or link the note to None.");
            if (note is { Link: CompetitorNoteLink.Range, RangeId: null })
                ModelState.AddModelError(NoteField(i, nameof(note.RangeId)), "Choose a Range, or link the note to None.");
        }
    }

    private protected Task<ApiCallResult<RepProductDto[]>>? StartNoteProductsTask(
        IEnumerable<Guid> alreadyLoadedIds, CancellationToken cancellationToken)
    {
        Guid[] linkedIds = [.. CompetitorNotes.SelectMany(note => note.ProductIds).Distinct().Except(alreadyLoadedIds)];
        return linkedIds.Length == 0 ? null : Api.GetRepProductsAsync(PricedLocationId, linkedIds, cancellationToken);
    }

    private protected async Task<IActionResult?> ApplyNoteProductsAsync(Task<ApiCallResult<RepProductDto[]>>? task)
    {
        if (task is null)
            return null;

        (RepProductDto[]? linked, IActionResult? failure) = await ReadOrFailAsync(task);
        if (failure is not null)
            return failure;

        foreach (RepProductDto product in linked!)
            Products[product.Id] = product;
        return null;
    }

    private protected Task<ApiCallResult<RepCategoryDto[]>> StartCategoriesTask(CancellationToken cancellationToken) =>
        Api.GetRepCategoriesAsync(cancellationToken);

    private protected async Task<IActionResult?> ApplyCategoriesAsync(Task<ApiCallResult<RepCategoryDto[]>>? task)
    {
        if (task is null)
            return null;

        (RepCategoryDto[]? categories, IActionResult? failure) = await ReadOrFailAsync(task);
        if (failure is not null)
            return failure;

        Categories = categories!;
        return null;
    }

    /// <summary>Starts reading the Ranges, or returns null when no note is linked to one.</summary>
    private protected Task<ApiCallResult<RepRangeDto[]>>? StartNoteRangesTask(CancellationToken cancellationToken) =>
        CompetitorNotes.Exists(note => note.Link == CompetitorNoteLink.Range)
            ? Api.GetRepRangesAsync(cancellationToken)
            : null;

    private protected async Task<IActionResult?> ApplyNoteRangesAsync(Task<ApiCallResult<RepRangeDto[]>>? task)
    {
        if (task is null)
            return null;

        (RepRangeDto[]? ranges, IActionResult? failure) = await ReadOrFailAsync(task);
        if (failure is not null)
            return failure;

        NoteRanges = ranges!;
        return null;
    }

    /// <summary>
    ///     Reads the notes' products that <see cref="Products" /> does not have yet. Returns what to answer instead of
    ///     the page when that fails.
    /// </summary>
    private protected Task<IActionResult?> LoadNoteProductsAsync(CancellationToken cancellationToken) =>
        ApplyNoteProductsAsync(StartNoteProductsTask(Products.Keys, cancellationToken));

    /// <summary>Returns what to answer instead of the page when reading them fails.</summary>
    private protected Task<IActionResult?> LoadCategoriesAsync(CancellationToken cancellationToken) =>
        ApplyCategoriesAsync(StartCategoriesTask(cancellationToken));

    /// <summary>Returns what to answer instead of the page when reading them fails.</summary>
    private protected Task<IActionResult?> LoadNoteRangesAsync(CancellationToken cancellationToken) =>
        ApplyNoteRangesAsync(StartNoteRangesTask(cancellationToken));

    /// <summary>
    ///     The lists cannot show a category or a Range that is archived, empty or restricted now, so the rep is told instead.
    /// </summary>
    private protected void ClearMissingChoices()
    {
        for (int i = 0; i < CompetitorNotes.Count; i++)
        {
            CompetitorNote note = CompetitorNotes[i];
            if (note.CategoryId is not null && !Array.Exists(Categories, category => category.Id == note.CategoryId))
            {
                note.CategoryId = null;
                ModelState.AddModelError(
                    NoteField(i, nameof(note.CategoryId)),
                    "The category that you chose is no longer available. Choose another.");
            }

            if (note.RangeId is not null && !Array.Exists(NoteRanges, range => range.Id == note.RangeId))
            {
                note.RangeId = null;
                ModelState.AddModelError(
                    NoteField(i, nameof(note.RangeId)), "The Range that you chose is no longer available. Choose another.");
            }
        }
    }

    /// <summary>Makes the fields show the form as it is now, not as it was sent. Only the errors are kept.</summary>
    private protected void ForgetSentValues()
    {
        foreach ((string key, var entry) in ModelState.ToArray())
        {
            if (entry!.Errors.Count == 0)
                ModelState.Remove(key);
        }
    }

    private bool HasNote(int note) => note >= 0 && note < CompetitorNotes.Count;

    private async Task<IActionResult> PickAsync(int note, string? problem, CancellationToken cancellationToken)
    {
        if (!HasNote(note) || CompetitorNotes[note].Link != CompetitorNoteLink.Products)
            return BadRequest();

        Task<ApiCallResult<RepProductMatchesDto>>? searchTask = string.IsNullOrWhiteSpace(NoteProductSearch)
            ? null
            : Api.FindRepProductsAsync(PricedLocationId, NoteProductSearch, null, null, null, cancellationToken);
        Task<IActionResult> showTask = ShowPageAsync(cancellationToken);

        if (searchTask is not null)
            await Task.WhenAll(showTask, searchTask);

        IActionResult page = await showTask;
        if (page is not PageResult)
            return page;

        RepProductMatchesDto? found = null;
        if (searchTask is not null)
        {
            ApiCallResult<RepProductMatchesDto> result = RecordAccess(await searchTask);
            if (result.Value is null)
                return StaffAccessFilter.Failure(result.StatusCode);
            found = result.Value;
        }

        RepProductDto[] likely =
            [.. LikelyNoteProducts.Select(id => Products.GetValueOrDefault(id)).OfType<RepProductDto>()];
        Picker = new NoteProductPicker(note, likely, found, problem);
        return page;
    }
}

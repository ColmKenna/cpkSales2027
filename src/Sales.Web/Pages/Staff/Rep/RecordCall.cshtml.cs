using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>
///     Records a call at one location. Nothing is stored until the call is saved: every button sends the whole
///     form, and the page shows it again. An in-person call is saved only after the rep has seen its summary. A
///     follow-up is recorded the same way, but starts from what is still not checked on the call that it adds to.
/// </summary>
[RequestFormLimits(ValueCountLimit = 2048)] // A full Call has more fields than a form can send by default.
public sealed class RecordCallModel(RepClient api) : StaffDataPageModel
{
    public const string InPerson = "InPerson";
    public const string Phone = "Phone";

    /// <summary>What <see cref="VisitFor" /> says when the call is for no one-off visit.</summary>
    public const string UsualVisit = "Usual";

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

        /// <summary>What the count is in: the product's unit when the page asked for it. Null until the page is shown.</summary>
        public string? Unit { get; set; }

        internal string CountUnit => Unit ?? Units.Each;

        /// <summary>
        ///     Whether the page put it on the call for the rep to count. A phone call and a follow-up leave out the
        ///     ones that the rep said nothing about.
        /// </summary>
        public bool IsSuggested { get; set; }

        /// <summary>Whether the rep has said nothing about it, which an in-person call saves as Not checked.</summary>
        internal bool IsBlank => !IsLow && string.IsNullOrWhiteSpace(Count);

        internal bool IsOnlySuggested => IsSuggested && IsBlank;
    }

    /// <summary>A product that the location orders on the call.</summary>
    public sealed class OrderLine
    {
        public Guid ProductId { get; set; }

        /// <summary>Text with a decimal point, whatever the server's language is.</summary>
        public string? Quantity { get; set; }

        /// <summary>What the quantity is in: the product's unit when the rep entered it.</summary>
        public string Unit { get; set; } = Units.Each;

        /// <summary>The products that the rep ordered this one instead of.</summary>
        public List<Guid> Replaces { get; set; } = [];

        internal decimal Amount => Units.Read(Quantity) ?? 0m;
        internal string QuantityText => Units.Describe(Amount, Unit);
    }

    /// <summary>What the rep noticed about competitors. It keeps only what its link uses.</summary>
    public sealed class CompetitorNote
    {
        // The browser counts a line break as one character but sends two.
        public string? Text { get; set => field = value?.ReplaceLineEndings("\n"); }

        public CompetitorNoteLink Link { get; set; }
        public List<Guid> ProductIds { get; set; } = [];
        public int? CategoryId { get; set; }

        internal bool HasLinked => ProductIds.Count > 0 || CategoryId is not null;
    }

    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }

    /// <summary>The call that this one adds to, or null when it stands alone.</summary>
    [BindProperty(SupportsGet = true)] public int? FollowUpOf { get; set; }

    /// <summary>Stays the same however often the form is sent, so that the call is recorded once.</summary>
    [BindProperty] public Guid SubmissionId { get; set; }

    [BindProperty] public string? Channel { get; set; }

    // The browser counts a line break as one character but sends two.
    [BindProperty] public string? PitchNotes { get; set => field = value?.ReplaceLineEndings("\n"); }

    [BindProperty] public List<StockLine> Stock { get; set; } = [];

    /// <summary>
    ///     What the location orders, which is saved with the call as one draft order. A product stays here when its
    ///     Low tick is cleared or it leaves the stock list.
    /// </summary>
    [BindProperty] public List<OrderLine> Order { get; set; } = [];

    /// <summary>The text in the quantity popover, which is empty until the rep types.</summary>
    [BindProperty] public string? OrderQuantity { get; set; }

    /// <summary>The unit that the quantity popover asked for the quantity in.</summary>
    [BindProperty] public string? OrderUnit { get; set; }

    [BindProperty] public List<CompetitorNote> CompetitorNotes { get; set; } = [];

    /// <summary>
    ///     The id of the single one-off visit that the call is for, or <see cref="UsualVisit" />. Null while the rep has not
    ///     said. A link to this page can choose a one-off.
    /// </summary>
    [BindProperty(SupportsGet = true)] public string? VisitFor { get; set; }

    /// <summary>Whether the page asked what the call is for, which it does while a one-off visit waits here.</summary>
    [BindProperty] public bool AsksVisitFor { get; set; }

    /// <summary>The outcome that the rep chose for each campaign, by the campaign's id. Null for no outcome.</summary>
    // Without a name, a form that has no campaigns would not bind.
    [BindProperty(Name = nameof(Outcomes))] public Dictionary<int, int?> Outcomes { get; set; } = [];

    /// <summary>The Ranges that the rep proposes to add to the chain.</summary>
    [BindProperty] public List<int> AddedRanges { get; set; } = [];

    /// <summary>The Agreed Ranges that the rep proposes to remove from the chain.</summary>
    [BindProperty] public List<int> RemovedRanges { get; set; } = [];

    /// <summary>The Range that is chosen in the list, ready to add.</summary>
    [BindProperty] public int? AddRangeId { get; set; }

    /// <summary>Whether the page offered a Range Review, which it does at a Master Location.</summary>
    [BindProperty] public bool AsksRanges { get; set; }

    /// <summary>What the rep searched for in the popover that links products to a competitor note.</summary>
    [BindProperty] public string? NoteProductSearch { get; set; }

    [BindProperty] public string? ProductSearch { get; set; }

    [BindProperty] public int? ProductCategoryId { get; set; }

    /// <summary>How many pages of the products found are shown.</summary>
    [BindProperty] public int ProductPages { get; set => field = Math.Clamp(value, 1, CallLimits.MaxProductPages); } = 1;

    /// <summary>Shown on the location's page, which reads the same entry.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    /// <summary>Whether this form's call was saved before with other content, so that it can never be saved again.</summary>
    public bool IsSavedAlready { get; private set; }

    /// <summary>The product whose quantity popover is open, or null when it is closed.</summary>
    public RepProductDto? Ordering { get; private set; }

    /// <summary>
    ///     The product that the popover's one is ordered instead of, or null when the rep did not choose it as a
    ///     Replacement.
    /// </summary>
    public RepProductDto? Replacing { get; private set; }

    /// <summary>The popover that links products to a competitor note, or null when it is closed.</summary>
    public NoteProductPicker? Picker { get; private set; }

    /// <summary>
    ///     The note, by its index, whose link the rep is changing, and to what. The page asks first, because that clears what the
    ///     note is linked to now.
    /// </summary>
    public (int Note, CompetitorNoteLink Link)? Relinking { get; private set; }

    /// <summary>Whether the page shows the summary of an in-person call instead of the form.</summary>
    public bool IsReview { get; private set; }

    public RepLocationDto Hub { get; private set; } = null!;

    /// <summary>The call that this one adds to. It is also null when the location is no longer the rep's.</summary>
    public LinkedCallDto? Original { get; private set; }

    /// <summary>When the location last had a stock check, or null when it never did.</summary>
    public DateTimeOffset? LastCheckedAt { get; private set; }

    /// <summary>Why each product was suggested. It includes products that the rep has removed from the list.</summary>
    public Dictionary<Guid, SuggestedProductDto> Suggested { get; private set; } = [];

    /// <summary>
    ///     The campaigns that the call can have an outcome for, and those that the rep chose one for before their visit was
    ///     made or cancelled. The saved call can be the one that made it, when its reply was lost.
    /// </summary>
    public CallCampaignDto[] Campaigns { get; private set; } = [];

    /// <summary>
    ///     The single one-off visits that the call can be for, and the one that the rep chose before it was made or
    ///     cancelled.
    /// </summary>
    public CallOneOffDto[] OneOffs { get; private set; } = [];

    /// <summary>The chain's Ranges and the active ones that it could have, by name. Empty at other locations.</summary>
    public ReviewedRangeDto[] Ranges { get; private set; } = [];

    public RepCategoryDto[] Categories { get; private set; } = [];

    /// <summary>What the search found, or null when nothing was searched for.</summary>
    public RepProductMatchesDto? Found { get; private set; }

    /// <summary>The products on the call that the rep may see now.</summary>
    public Dictionary<Guid, RepProductDto> Products { get; private set; } = [];

    /// <summary>The low-stock levels that apply here to the products in the stock list.</summary>
    public Dictionary<Guid, LowStockLevelDto> LowStockLevels { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return NotFound();

        SubmissionId = Guid.CreateVersion7();
        IActionResult page = await ShowAsync(cancellationToken);

        // The location's own page explains why nothing can be recorded.
        return Hub is { CanRecord: false } ? RedirectToPage("./LocationHub", new { LocationId }) : page;
    }

    /// <summary>Saves the call, or shows the summary first when it was in person and has not been confirmed.</summary>
    public async Task<IActionResult> OnPostAsync(bool confirmed, CancellationToken cancellationToken)
    {
        // Every field is text that Validate checks, so only a form that this page did not make fails to bind.
        if (!ModelState.IsValid || SubmissionId == Guid.Empty)
            return BadRequest();

        // A Range that the rep chose without pressing Add Range is meant too.
        AddChosenRange();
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
                [.. Recorded.Select(line => new StockEntryDto(
                    line.ProductId, ReadCount(line), line.IsLow, line.CountUnit))],
                [.. Order.Select(line => new OrderEntryDto(line.ProductId, line.Amount, line.Unit))],
                [.. CompetitorNotes.Select(note => new CompetitorNoteEntryDto(
                    note.Text, note.Link, [.. note.ProductIds], note.CategoryId))],
                FollowUpOf,
                [.. Order.SelectMany(line => line.Replaces.Distinct()
                    .Select(replaced => new ReplacedProductDto(replaced, line.ProductId)))],
                [.. ChosenOutcomes],
                OneOffId)
            {
                RangeChanges =
                [
                    .. AddedRanges.Distinct().Select(id => new RangeChangeDto(id, RangeChangeKinds.Assign)),
                    .. RemovedRanges.Distinct().Select(id => new RangeChangeDto(id, RangeChangeKinds.Remove))
                ]
            },
            cancellationToken));
        if (result.Value is { } saved)
        {
            StatusMessage = $"{RecordedActivityDto.DescribeCall(saved.Channel, FollowUpOf is not null)} saved." +
                (Order.Count > 0 ? " Its Order is a Draft." : null) +
                (HasRangeChanges ? " Its Range changes wait for Head Office." : null);
            return RedirectToPage("./LocationHub", new { LocationId });
        }

        switch (result.StatusCode)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest:
                return StaffAccessFilter.Failure(result.StatusCode);
            case HttpStatusCode.NotFound or HttpStatusCode.Gone:
                // Showing the page again says that the location is no longer the rep's, or closed.
                break;
            case HttpStatusCode.Conflict:
                IsSavedAlready = true;
                ErrorMessage = "This Call was saved already, and what you changed since was not.";
                break;
            case HttpStatusCode.UnprocessableEntity:
                ErrorMessage = "The Call is not saved yet. Remove the products that are no longer available to you." +
                    (Order.Count > 0 ? " Remove what can no longer be ordered from the Draft Order too." : null) +
                    (CompetitorNotes.Any(note => note.CategoryId is not null)
                        ? " Check the category of your competitor notes too."
                        : null);
                break;
            case HttpStatusCode.PreconditionFailed:
                return await ShowWithoutClosedChoicesAsync(cancellationToken);
            default:
                ErrorMessage = "Saving did not finish. Choose Save Call to try again. It will be recorded only once.";
                break;
        }

        return await ShowAsync(cancellationToken);
    }

    /// <summary>Takes off the outcomes, the one-off visit or the Range changes that the call was refused for, and says so.</summary>
    private async Task<IActionResult> ShowWithoutClosedChoicesAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await ShowAsync(cancellationToken);
        if (ChosenOneOff is { IsWaiting: false } made)
        {
            VisitFor = null;
            OneOffs = [.. OneOffs.Except([made])];
            ErrorMessage = "The Call is not saved yet. The one-off visit that you chose was made or cancelled since." +
                (OneOffs.Length > 0 ? " Choose again what this Call is for." : " Save the Call again as the usual visit.");
            return page;
        }

        CallCampaignDto[] closed = [.. Campaigns.Where(campaign => !campaign.IsWaiting)];
        foreach (CallCampaignDto campaign in closed)
            Outcomes.Remove(campaign.Campaign.Id);
        Campaigns = [.. Campaigns.Except(closed)];
        int[] closedRanges = closed.Length > 0
            ? []
            :
            [
                .. AddedRanges.Where(id => FindRange(id) is not { CanAdd: true, IsWaiting: false }),
                .. RemovedRanges.Where(id => FindRange(id) is not { IsAgreed: true, IsWaiting: false })
            ];
        if (closedRanges.Length > 0)
        {
            AddedRanges.RemoveAll(closedRanges.Contains);
            RemovedRanges.RemoveAll(closedRanges.Contains);
            ErrorMessage = "The Call is not saved yet. These Range changes can't be proposed any more, so they were taken off: " +
                string.Join(", ", closedRanges.Select(DescribeRange)) +
                ". Someone else proposed or decided one for the same Range, or the Range or the chain has changed. " +
                "Save the Call again without them.";
            return page;
        }

        ErrorMessage = closed.Length == 0
            ? "The Call is not saved yet, because what you can choose here has changed. Check your choices and save it again."
            : "The Call is not saved yet. The visit for " +
              string.Join(" and ", closed.Select(campaign => $"\"{campaign.Campaign.Name}\"")) +
              " was made or cancelled since you chose an outcome, so that outcome was taken off. Save the Call again without it.";
        return page;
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
        if (!MakeRoomFor(productId))
            return ShowAsync(cancellationToken);

        if (line is null)
            Stock.Add(line = new StockLine { ProductId = productId });
        line.IsSuggested = false;
        line.IsLow |= mention is Mention.Low or Mention.Out;
        if (mention == Mention.Out)
            line.Count = "0";

        return ShowAsync(cancellationToken);
    }

    /// <summary>Checks that the call can hold a product. If it cannot, the page says so.</summary>
    private bool MakeRoomFor(Guid productId)
    {
        if (ProductIds.Contains(productId))
            return true;

        // A phone call does not show or save the suggestions, so they must not take the place of a product.
        if (Channel == Phone && ProductIds.Count() >= CallLimits.MaxProducts &&
            Stock.FindLast(l => l.IsOnlySuggested && FindOrdered(l.ProductId) is null) is { } unused)
            Stock.Remove(unused);
        if (ProductIds.Count() < CallLimits.MaxProducts)
            return true;

        ErrorMessage = $"A Call can have up to {CallLimits.MaxProducts} products.";
        return false;
    }

    public Task<IActionResult> OnPostRemoveAsync(Guid productId, CancellationToken cancellationToken)
    {
        Stock.RemoveAll(line => line.ProductId == productId);
        return ShowAsync(cancellationToken);
    }

    /// <summary>Opens the popover that asks how many of a product to order.</summary>
    /// <param name="replaces">The product that the rep orders it instead of, if any.</param>
    public async Task<IActionResult> OnPostOrderAsync(
        Guid productId, Guid? replaces, CancellationToken cancellationToken)
    {
        IActionResult page = await ShowAsync(cancellationToken, productId, replaces);

        // A quantity in the unit that the product had before says nothing about the new one.
        OrderQuantity = FindOrdered(productId) is { } line && line.Unit == Ordering?.Measure.Unit ? line.Quantity : null;
        return page;
    }

    /// <summary>Puts a product on the order, or changes how much of it is ordered, and closes the popover.</summary>
    /// <param name="replaces">The product that the rep orders it instead of, if any.</param>
    public async Task<IActionResult> OnPostSetOrderAsync(
        Guid productId, Guid? replaces, CancellationToken cancellationToken)
    {
        // The page reads the product as it is sold now, which decides what quantity it can have.
        IActionResult page = await ShowAsync(cancellationToken, productId, replaces);
        if (Ordering is not { Measure: var measure } ordered)
            return page;

        string? problem = (OrderUnit ?? Units.Each) == measure.Unit
            ? measure.FindProblem(Units.Read(OrderQuantity))
            : "How this product is sold has just changed. Check the quantity";
        if (problem is not null)
        {
            ModelState.AddModelError(nameof(OrderQuantity), problem);
            return page;
        }

        OrderLine? line = FindOrdered(productId);
        if (line is null && !MakeRoomFor(productId))
        {
            Ordering = null;
            return page;
        }

        // A Replacement may be new to the call, so the page has not read it on its own.
        Products.TryAdd(productId, ordered);
        if (line is null)
            Order.Add(line = new OrderLine { ProductId = productId });
        if (Replacing is { } original && !line.Replaces.Contains(original.Id))
            line.Replaces.Add(original.Id);
        line.Quantity = Units.Format(Units.Read(OrderQuantity)!.Value);
        line.Unit = measure.Unit;
        Ordering = null;
        return page;
    }

    public Task<IActionResult> OnPostRemoveOrderAsync(Guid productId, CancellationToken cancellationToken)
    {
        Order.RemoveAll(line => line.ProductId == productId);
        return ShowAsync(cancellationToken);
    }

    public Task<IActionResult> OnPostAddRangeAsync(CancellationToken cancellationToken)
    {
        AddChosenRange();
        return ShowAsync(cancellationToken);
    }

    public Task<IActionResult> OnPostRemoveRangeAsync(int rangeId, CancellationToken cancellationToken)
    {
        AddedRanges.RemoveAll(id => id == rangeId);
        return ShowAsync(cancellationToken);
    }

    private void AddChosenRange()
    {
        if (AddRangeId is { } id && !AddedRanges.Contains(id))
            AddedRanges.Add(id);
        AddRangeId = null;
    }

    public Task<IActionResult> OnPostAddNoteAsync(CancellationToken cancellationToken)
    {
        if (CompetitorNotes.Count < CallLimits.MaxCompetitorNotes)
            CompetitorNotes.Add(new CompetitorNote());
        return ShowAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostRemoveNoteAsync(int note, CancellationToken cancellationToken)
    {
        if (!HasNote(note))
            return BadRequest();

        CompetitorNotes.RemoveAt(note);
        return await ShowAsync(cancellationToken);
    }

    /// <summary>Changes what a note is linked to. Unless clear is set, the page asks before anything is lost.</summary>
    public async Task<IActionResult> OnPostLinkNoteAsync(
        int note, CompetitorNoteLink link, bool clear, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || !HasNote(note))
            return BadRequest();

        CompetitorNote linked = CompetitorNotes[note];
        if (linked.Link == link)
            return await ShowAsync(cancellationToken);
        if (linked.HasLinked && !clear)
        {
            Relinking = (note, link);
            return await ShowAsync(cancellationToken);
        }

        linked.Link = link;
        linked.ProductIds = [];
        linked.CategoryId = null;
        return link == CompetitorNoteLink.Products
            ? await PickAsync(note, null, cancellationToken)
            : await ShowAsync(cancellationToken);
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
        return await ShowAsync(cancellationToken);
    }

    private bool HasNote(int note) => note >= 0 && note < CompetitorNotes.Count;

    private async Task<IActionResult> PickAsync(int note, string? problem, CancellationToken cancellationToken)
    {
        if (!HasNote(note) || CompetitorNotes[note].Link != CompetitorNoteLink.Products)
            return BadRequest();

        Task<ApiCallResult<RepProductMatchesDto>>? searchTask = string.IsNullOrWhiteSpace(NoteProductSearch)
            ? null
            : api.FindRepProductsAsync(LocationId, NoteProductSearch, null, null, 1, cancellationToken);
        Task<IActionResult> showTask = ShowAsync(cancellationToken);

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

        // The rep has just looked at what is on the call, so the note is most likely about one of those.
        RepProductDto[] onCall =
        [
            .. Stock.Where(line => !line.IsBlank)
                .Select(line => Products.GetValueOrDefault(line.ProductId))
                .OfType<RepProductDto>()
        ];
        Picker = new NoteProductPicker(note, onCall, found, problem);
        return page;
    }

    /// <summary>What replaces a product on the call, ready to order.</summary>
    /// <param name="hasId">Whether the page comes back to this list. Only one list of a product can have the id.</param>
    /// <param name="isInStock">Whether it is beneath a product in the stock list, which orders only what is Low.</param>
    internal ReplacementList ListReplacements(RepProductDto product, bool hasId, bool isInStock) => new(
        product,
        id => FindOrdered(id)?.QuantityText,
        id => Url.Page(
            null, "Order", new { LocationId, productId = id, replaces = product.Id }, null, null, ReplacementsId(product.Id)))
    {
        // While the popover is open, its box has the id.
        Id = hasId && OrderingFieldId != ReplacementsId(product.Id) ? ReplacementsId(product.Id) : null,
        CssClass = isInStock && FindOrdered(product.Id) is null && DescribeReplacements(product.Id) is null ? "low-only" : null,
        IsInForm = true
    };

    /// <summary>The id of the box in the quantity popover, or null when it is closed.</summary>
    internal string? OrderingFieldId =>
        Ordering is null ? null : Replacing is null ? $"order-{Ordering.Id}" : ReplacementsId(Replacing.Id);

    internal static string ReplacementsId(Guid productId) => $"replace-{productId}";

    /// <summary>What is on the order instead of a product, such as "Suncream 200ml, 6", or null when nothing is.</summary>
    internal string? DescribeReplacements(Guid productId) =>
        Order.Where(line => line.Replaces.Contains(productId) && Products.ContainsKey(line.ProductId))
            .Select(line => $"{Products[line.ProductId].Name}, {line.QuantityText}")
            .ToArray() is { Length: > 0 } replacements
            ? string.Join("; ", replacements)
            : null;

    internal OrderLine? FindOrdered(Guid productId) => Order.Find(line => line.ProductId == productId);

    /// <summary>The single one-off visit that the call is for, or null.</summary>
    internal int? OneOffId =>
        int.TryParse(VisitFor, NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : null;

    internal CallOneOffDto? ChosenOneOff => Array.Find(OneOffs, item => item.OneOff.Id == OneOffId);

    private IEnumerable<int> ChosenOutcomes => Outcomes.Values.OfType<int>();

    /// <summary>The outcome that the rep chose for a campaign, or null.</summary>
    internal CampaignOutcomeDto? FindOutcome(CallCampaignDto campaign) =>
        Outcomes.GetValueOrDefault(campaign.Campaign.Id) is { } id
            ? Array.Find(campaign.Outcomes, outcome => outcome.Id == id)
            : null;

    internal bool HasRangeChanges => AddedRanges.Count + RemovedRanges.Count > 0;

    /// <summary>Whether the page has a Range Review. What the rep chose stays in sight if the location has lost its branches since.</summary>
    internal bool ShowsRangeReview => Hub.Chain is not null || HasRangeChanges;

    private ReviewedRangeDto? FindRange(int id) => Array.Find(Ranges, range => range.Id == id);

    internal string DescribeRange(int id) => FindRange(id)?.FullName ?? "Unavailable Range";

    private IEnumerable<Guid> ProductIds =>
        Stock.Select(line => line.ProductId).Union(Order.Select(line => line.ProductId));

    internal static string CountField(int index) => $"{nameof(Stock)}[{index}].{nameof(StockLine.Count)}";

    internal static string NoteField(int index, string field) => $"{nameof(CompetitorNotes)}[{index}].{field}";

    internal static string ReplacesField(int index) => $"{nameof(Order)}[{index}].{nameof(OrderLine.Replaces)}";

    /// <summary>What a note is linked to, or null when it is linked to nothing.</summary>
    internal string? DescribeLink(CompetitorNote note) => note.Link switch
    {
        CompetitorNoteLink.Products => "Products: " + string.Join(", ", note.ProductIds.Select(
            id => Products.GetValueOrDefault(id)?.Name ?? "Unavailable product")),
        CompetitorNoteLink.Category => "Category: " + (Array.Find(Categories, c => c.Id == note.CategoryId) is { } category
            ? string.Join(" > ", category.Path)
            : "No longer available to you"),
        _ => null
    };

    /// <summary>The lines that saving the call would keep.</summary>
    internal IEnumerable<StockLine> Recorded =>
        Channel == Phone || FollowUpOf is not null ? Stock.Where(line => !line.IsOnlySuggested) : Stock;

    private void Validate()
    {
        if (Channel is not (InPerson or Phone))
            ModelState.AddModelError(nameof(Channel), "Choose In person or Phone.");
        if (AsksVisitFor && Channel == InPerson && OneOffId is null && VisitFor != UsualVisit)
            ModelState.AddModelError(nameof(VisitFor), "Choose what this Call is for.");

        if (PitchNotes?.Trim().Length > CallLimits.MaxPitchNotesLength)
            ModelState.AddModelError(
                nameof(PitchNotes), $"Enter up to {CallLimits.MaxPitchNotesLength} characters.");
        else if (string.IsNullOrWhiteSpace(PitchNotes) && CompetitorNotes.Count == 0 && !ChosenOutcomes.Any() && !HasRangeChanges &&
                 (Channel == InPerson ? Stock.All(line => line.IsBlank) : !Recorded.Any()))
            ModelState.AddModelError(
                nameof(PitchNotes),
                (Channel == InPerson
                    ? "Enter pitch notes or a competitor note, or count a product or tick Low."
                    : "Enter pitch notes, or add a competitor note or a product.") +
                (Outcomes.Count > 0 ? " A campaign outcome is enough too." : null) +
                (AsksRanges ? " A Range change is enough too." : null));
        if (AddedRanges.Count + RemovedRanges.Count > CallLimits.MaxRangeChanges)
            ModelState.AddModelError(
                nameof(AddRangeId), $"Propose up to {CallLimits.MaxRangeChanges} Range changes on one Call.");

        for (int i = 0; i < Stock.Count; i++)
        {
            if (FindCountProblem(Stock[i]) is { } problem)
                ModelState.AddModelError(CountField(i), problem);
        }

        for (int i = 0; i < CompetitorNotes.Count; i++)
        {
            CompetitorNote note = CompetitorNotes[i];
            if (string.IsNullOrWhiteSpace(note.Text))
                ModelState.AddModelError(NoteField(i, nameof(note.Text)), "Enter the note or remove it.");
            else if (note.Text.Trim().Length > CallLimits.MaxCompetitorNoteLength)
                ModelState.AddModelError(
                    NoteField(i, nameof(note.Text)), $"Enter up to {CallLimits.MaxCompetitorNoteLength} characters.");
            if (note is { Link: CompetitorNoteLink.Products, ProductIds.Count: 0 })
                ModelState.AddModelError(NoteField(i, nameof(note.ProductIds)), "Add a product, or link the note to None.");
            if (note is { Link: CompetitorNoteLink.Category, CategoryId: null })
                ModelState.AddModelError(
                    NoteField(i, nameof(note.CategoryId)), "Choose a category, or link the note to None.");
        }
    }

    private string? FindCountProblem(StockLine line)
    {
        if (string.IsNullOrWhiteSpace(line.Count))
            return Channel == Phone && line is { IsBlank: true, IsSuggested: false } ? "Enter a count or tick Low." : null;
        if (ReadCount(line) is not null)
            return null;
        return Units.DescribeCountProblem(line.Count, line.CountUnit);
    }

    internal static decimal? ReadCount(StockLine line) => Units.ReadCount(line.Count, line.CountUnit);

    /// <param name="orderingId">The product to open the quantity popover for, if any.</param>
    /// <param name="replacesId">The product that the rep orders that one instead of, if any.</param>
    private async Task<IActionResult> ShowAsync(
        CancellationToken cancellationToken, Guid? orderingId = null, Guid? replacesId = null)
    {
        bool isGet = HttpMethods.IsGet(Request.Method);
        Task<ApiCallResult<RepLocationDto>> hubTask = api.GetRepLocationAsync(LocationId, cancellationToken);

        Guid[] productIds = isGet ? [] : [.. ProductIds];
        Task<ApiCallResult<RepProductDto[]>>? productsTask = productIds.Length > 0
            ? api.GetRepProductsAsync(LocationId, productIds, cancellationToken)
            : null;
        Task<ApiCallResult<LowStockLevelDto[]>>? levelsTask = !isGet && !IsReview && Stock.Count > 0
            ? api.GetLowStockLevelsAsync(LocationId, Stock.Select(line => line.ProductId).Distinct(), cancellationToken)
            : null;
        Guid[] linkedIds = isGet
            ? []
            : [.. CompetitorNotes.SelectMany(note => note.ProductIds).Distinct().Except(productIds)];
        Task<ApiCallResult<RepProductDto[]>>? linkedTask = linkedIds.Length > 0
            ? api.GetRepProductsAsync(LocationId, linkedIds, cancellationToken)
            : null;
        Task<ApiCallResult<RepCategoryDto[]>>? categoriesTask =
            !IsReview || CompetitorNotes.Any(note => note.CategoryId is not null)
                ? api.GetRepCategoriesAsync(cancellationToken)
                : null;
        Task<ApiCallResult<RepProductMatchesDto>>? foundTask =
            !IsReview && (!string.IsNullOrWhiteSpace(ProductSearch) || ProductCategoryId is not null)
                ? api.FindRepProductsAsync(LocationId, ProductSearch, ProductCategoryId, null, ProductPages, cancellationToken)
                : null;

        List<Task> wave1 = [hubTask];
        if (productsTask is not null)
            wave1.Add(productsTask);
        if (levelsTask is not null)
            wave1.Add(levelsTask);
        if (linkedTask is not null)
            wave1.Add(linkedTask);
        if (categoriesTask is not null)
            wave1.Add(categoriesTask);
        if (foundTask is not null)
            wave1.Add(foundTask);
        if (wave1.Count > 1)
            await Task.WhenAll(wave1);

        ApiCallResult<RepLocationDto> hub = RecordAccess(await hubTask);
        if (hub.Value is null)
            return StaffAccessFilter.Failure(hub.StatusCode);
        Hub = hub.Value;

        if (Hub.IsAssigned)
        {
            Task<ApiCallResult<CallCampaignDto[]>> campaignsTask = api.GetCallCampaignsAsync(
                LocationId, ChosenOutcomes, cancellationToken);
            Task<ApiCallResult<CallOneOffDto[]>> oneOffsTask = api.GetCallOneOffsAsync(
                LocationId, OneOffId, cancellationToken);
            Task<ApiCallResult<ReviewedRangeDto[]>>? rangesTask = ShowsRangeReview
                ? api.GetReviewedRangesAsync(LocationId, cancellationToken)
                : null;
            Task<ApiCallResult<FollowUpStartDto>>? startTask = FollowUpOf is { } followUpOf
                ? api.GetFollowUpStartAsync(LocationId, followUpOf, cancellationToken)
                : null;
            Task<ApiCallResult<SuggestedStockDto>>? suggestedTask = FollowUpOf is null && !IsReview
                ? api.GetSuggestedStockAsync(LocationId, cancellationToken)
                : null;

            List<Task> wave2 = [campaignsTask, oneOffsTask];
            if (rangesTask is not null)
                wave2.Add(rangesTask);
            if (startTask is not null)
                wave2.Add(startTask);
            if (suggestedTask is not null)
                wave2.Add(suggestedTask);
            await Task.WhenAll(wave2);

            ApiCallResult<CallCampaignDto[]> campaigns = RecordAccess(await campaignsTask);
            if (campaigns.Value is null)
                return StaffAccessFilter.Failure(campaigns.StatusCode);
            Campaigns = campaigns.Value;

            ApiCallResult<CallOneOffDto[]> oneOffs = RecordAccess(await oneOffsTask);
            if (oneOffs.Value is null)
                return StaffAccessFilter.Failure(oneOffs.StatusCode);
            OneOffs = oneOffs.Value;

            if (rangesTask is not null)
            {
                ApiCallResult<ReviewedRangeDto[]> ranges = RecordAccess(await rangesTask);
                if (ranges.Value is null)
                    return StaffAccessFilter.Failure(ranges.StatusCode);
                Ranges = ranges.Value;
            }

            if (startTask is not null)
            {
                ApiCallResult<FollowUpStartDto> start = RecordAccess(await startTask);
                if (start.Value is null)
                    return StaffAccessFilter.Failure(start.StatusCode);
                Original = start.Value.Original;
                SuggestOnNewForm(start.Value.NotChecked);
            }
            else if (suggestedTask is not null)
            {
                ApiCallResult<SuggestedStockDto> suggested = RecordAccess(await suggestedTask);
                if (suggested.Value is null)
                    return StaffAccessFilter.Failure(suggested.StatusCode);
                LastCheckedAt = suggested.Value.LastCheckedAt;
                SuggestOnNewForm(suggested.Value.Items);
            }
        }

        if (isGet)
        {
            productIds = [.. ProductIds];
            if (productIds.Length > 0)
                productsTask = api.GetRepProductsAsync(LocationId, productIds, cancellationToken);
            if (!IsReview && Stock.Count > 0)
                levelsTask = api.GetLowStockLevelsAsync(
                    LocationId, Stock.Select(line => line.ProductId).Distinct(), cancellationToken);
            if (productsTask is not null && levelsTask is not null)
                await Task.WhenAll(productsTask, levelsTask);
        }

        if (productsTask is not null)
        {
            ApiCallResult<RepProductDto[]> products = RecordAccess(await productsTask);
            if (products.Value is null)
                return StaffAccessFilter.Failure(products.StatusCode);
            Products = products.Value.ToDictionary(product => product.Id);
        }

        if (levelsTask is not null)
        {
            // The hint is only a help, so the rep can carry on without it.
            ApiCallResult<LowStockLevelDto[]> levels = await levelsTask;
            LowStockLevels = (levels.Value ?? []).ToDictionary(level => level.ProductId);
        }

        if (linkedTask is not null)
        {
            ApiCallResult<RepProductDto[]> linked = RecordAccess(await linkedTask);
            if (linked.Value is null)
                return StaffAccessFilter.Failure(linked.StatusCode);
            foreach (RepProductDto product in linked.Value)
                Products[product.Id] = product;
        }

        // A count stays in the unit that the rep entered it in, even if the product's changes before the call is saved.
        foreach (StockLine line in Stock)
        {
            if (line.Unit is null || string.IsNullOrWhiteSpace(line.Count))
                line.Unit = Products.GetValueOrDefault(line.ProductId)?.Measure.Unit ?? line.Unit;
        }

        // A product that the rep may no longer see or order has no popover. Its line says why.
        if (orderingId is { } id)
        {
            Replacing = replacesId is { } originalId ? Products.GetValueOrDefault(originalId) : null;
            RepProductDto? wanted = Products.GetValueOrDefault(id) ?? Replacing?.FindReplacement(id);
            if (wanted is { IsOrderable: true })
                Ordering = wanted;
            else if (replacesId is not null)
                ErrorMessage = "Nothing was added to the Draft Order, because that Replacement can no longer be ordered here.";
        }

        if (categoriesTask is not null)
        {
            ApiCallResult<RepCategoryDto[]> categories = RecordAccess(await categoriesTask);
            if (categories.Value is null)
                return StaffAccessFilter.Failure(categories.StatusCode);
            Categories = categories.Value;
        }

        // The list cannot show a category that is archived, empty or restricted now, so the rep is told instead.
        for (int i = 0; i < CompetitorNotes.Count && !IsReview; i++)
        {
            CompetitorNote note = CompetitorNotes[i];
            if (note.CategoryId is null || Array.Exists(Categories, category => category.Id == note.CategoryId))
                continue;
            note.CategoryId = null;
            ModelState.AddModelError(
                NoteField(i, nameof(note.CategoryId)), "The category that you chose is no longer available. Choose another.");
        }

        if (foundTask is not null)
        {
            ApiCallResult<RepProductMatchesDto> found = RecordAccess(await foundTask);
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

    private void SuggestOnNewForm(SuggestedProductDto[] products)
    {
        Suggested = products.ToDictionary(product => product.Id);

        // Only a new form starts with the list. After that, the form says what the rep has kept.
        if (HttpMethods.IsGet(Request.Method))
            Stock = [.. products.Select(product => new StockLine { ProductId = product.Id, IsSuggested = true })];
    }
}

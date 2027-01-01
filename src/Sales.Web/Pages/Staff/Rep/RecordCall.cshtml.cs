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
public sealed class RecordCallModel(RepClient api) : CompetitorNotePageModel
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

    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }

    private protected override RepClient Api => api;
    private protected override int? PricedLocationId => LocationId;

    public override CompetitorNoteWording Wording { get; } = new(
        "Competitor Notes",
        "Write down which competitor products you saw. You can link a note to our products, to a Range or to a category.",
        "Add a competitor note",
        $"A Call can have up to {CallLimits.MaxCompetitorNotes} competitor notes.",
        "On this Call");

    public override IDictionary<string, string> FormRoute => new Dictionary<string, string>
    {
        ["locationId"] = LocationId.ToString(CultureInfo.InvariantCulture)
    };

    /// <summary>The call that this one adds to, or null when it stands alone.</summary>
    [BindProperty(SupportsGet = true)] public int? FollowUpOf { get; set; }

    /// <summary>Stays the same however often the form is sent, so that the call is recorded once.</summary>
    [BindProperty] public Guid SubmissionId { get; set; }

    [BindProperty] public string? Channel { get; set; }

    // The browser counts a line break as one character but sends two.
    [BindProperty] public string? PitchNotes { get; set => field = CallFormHelpers.NormalizeLineEndings(value); }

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

    [BindProperty] public string? ProductSearch { get; set; }

    [BindProperty] public int? ProductCategoryId { get; set; }

    /// <summary>The last product on the previous page, as an opaque cursor.</summary>
    [BindProperty] public string? ProductCursor { get; set; }

    public string? ErrorMessage { get; private set; }

    /// <summary>Whether this form's call was saved before with other content, so that it can never be saved again.</summary>
    public bool IsSavedAlready { get; private set; }

    /// <summary>The offers on the order as it is on the page. Null without an order, or when they could not be read.</summary>
    public UnsavedOrderOffersDto? Offers { get; private set; }

    /// <summary>The product whose quantity popover is open, or null when it is closed.</summary>
    public RepProductDto? Ordering { get; private set; }

    /// <summary>
    ///     The product that the popover's one is ordered instead of, or null when the rep did not choose it as a
    ///     Replacement.
    /// </summary>
    public RepProductDto? Replacing { get; private set; }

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

    /// <summary>What the search found, or null when nothing was searched for.</summary>
    public RepProductMatchesDto? Found { get; private set; }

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
    /// <param name="thenBranches">Whether the rep goes on to the multi-branch order once the call is saved.</param>
    public async Task<IActionResult> OnPostAsync(
        bool confirmed, bool thenBranches, CancellationToken cancellationToken)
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

        ApiCallResult<SavedCallDto> result = await ReadAccessAsync(
            api.SaveCallAsync(LocationId, BuildSaveCallDto(), cancellationToken));
        if (result.Value is { } saved)
        {
            StatusMessage = $"{RecordedActivityDto.DescribeCall(saved.Channel, FollowUpOf is not null)} saved." +
                (Order.Count > 0 ? " Its Order is a Draft." : null) +
                (HasRangeChanges ? " Its Range changes wait for Head Office." : null);
            return RedirectToPage(thenBranches ? "./MultiBranchOrder" : "./LocationHub", new { LocationId });
        }

        return await HandleSaveFailureAsync(result.StatusCode, cancellationToken);
    }

    private SaveCallDto BuildSaveCallDto() => new(
        SubmissionId,
        Channel!,
        PitchNotes,
        [.. Recorded.Select(line => new StockEntryDto(line.ProductId, ReadCount(line), line.IsLow, line.CountUnit))],
        OrderEntries,
        NoteEntries,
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
    };

    private async Task<IActionResult> HandleSaveFailureAsync(
        HttpStatusCode? statusCode, CancellationToken cancellationToken)
    {
        switch (statusCode)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest:
                return StaffAccessFilter.Failure(statusCode);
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
                    (DescribeNoteChoices() is { } choices ? $" Check the {choices} of your competitor notes too." : null);
                break;
            case HttpStatusCode.PreconditionFailed:
                return await ShowWithoutClosedChoicesAsync(cancellationToken);
            default:
                ErrorMessage = "Saving did not finish. Choose Save Call to try again. It will be recorded only once.";
                break;
        }

        return await ShowAsync(cancellationToken);
    }

    /// <summary>What competitor notes have that can be unavailable, besides products. Null when they have none.</summary>
    private string? DescribeNoteChoices() =>
        (CompetitorNotes.Exists(note => note.CategoryId is not null), CompetitorNotes.Exists(note => note.RangeId is not null)) switch
        {
            (true, true) => "category and Range",
            (true, false) => "category",
            (false, true) => "Range",
            _ => null
        };

    /// <summary>Takes off the outcomes, the one-off visit or the Range changes that the call was refused for, and says so.</summary>
    private async Task<IActionResult> ShowWithoutClosedChoicesAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await ShowAsync(cancellationToken);
        if (TryHandleClosedOneOff() || TryHandleClosedRanges())
            return page;

        CallCampaignDto[] closed = [.. Campaigns.Where(campaign => !campaign.IsWaiting)];
        foreach (CallCampaignDto campaign in closed)
            Outcomes.Remove(campaign.Campaign.Id);
        Campaigns = [.. Campaigns.Except(closed)];
        ErrorMessage = closed.Length == 0
            ? "The Call is not saved yet, because what you can choose here has changed. Check your choices and save it again."
            : "The Call is not saved yet. The visit for " +
              string.Join(" and ", closed.Select(campaign => $"\"{campaign.Campaign.Name}\"")) +
              " was made or cancelled since you chose an outcome, so that outcome was taken off. Save the Call again without it.";
        return page;
    }

    private bool TryHandleClosedOneOff()
    {
        if (ChosenOneOff is not { IsWaiting: false } made)
            return false;

        VisitFor = null;
        OneOffs = [.. OneOffs.Except([made])];
        ErrorMessage = "The Call is not saved yet. The one-off visit that you chose was made or cancelled since." +
            (OneOffs.Length > 0 ? " Choose again what this Call is for." : " Save the Call again as the usual visit.");
        return true;
    }

    private bool TryHandleClosedRanges()
    {
        if (Campaigns.Any(campaign => !campaign.IsWaiting))
            return false;

        int[] closedRanges =
        [
            .. AddedRanges.Where(id => FindRange(id) is not { CanAdd: true, IsWaiting: false }),
            .. RemovedRanges.Where(id => FindRange(id) is not { IsAgreed: true, IsWaiting: false })
        ];
        if (closedRanges.Length == 0)
            return false;

        AddedRanges.RemoveAll(closedRanges.Contains);
        RemovedRanges.RemoveAll(closedRanges.Contains);
        ErrorMessage = "The Call is not saved yet. These Range changes can't be proposed any more, so they were taken off: " +
            string.Join(", ", closedRanges.Select(DescribeRange)) +
            ". Someone else proposed or decided one for the same Range, or the Range or the chain has changed. " +
            "Save the Call again without them.";
        return true;
    }

    /// <summary>Shows the form again: to search for products, or to change a call after its summary.</summary>
    public Task<IActionResult> OnPostEditAsync(CancellationToken cancellationToken)
    {
        ProductCursor = null;
        return ShowAsync(cancellationToken);
    }

    public Task<IActionResult> OnPostPageAsync(string? cursor, CancellationToken cancellationToken)
    {
        ProductCursor = string.IsNullOrEmpty(cursor) ? null : cursor;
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
        // The page reads the product as it is sold now, which decides what quantity it can have. Its offers follow from that.
        IActionResult page = await ShowAsync(cancellationToken, productId, replaces, readsOffers: false);
        if (Ordering is { Measure: var measure } ordered)
        {
            if (ValidateOrderQuantity(measure) is { } problem)
                ModelState.AddModelError(nameof(OrderQuantity), problem);
            else
            {
                UpsertOrderLine(productId, ordered, measure.Unit, Units.Read(OrderQuantity)!.Value);
                Ordering = null;
            }
        }

        if (page is PageResult && StartOffersTask(cancellationToken) is { } offersTask)
            Offers = (await offersTask).Value;
        return page;
    }

    private string? ValidateOrderQuantity(MeasureDto measure) =>
        (OrderUnit ?? Units.Each) == measure.Unit
            ? measure.FindProblem(Units.Read(OrderQuantity))
            : "How this product is sold has just changed. Check the quantity";

    private void UpsertOrderLine(Guid productId, RepProductDto ordered, string unit, decimal quantity)
    {
        OrderLine? line = FindOrdered(productId);
        if (line is null && !MakeRoomFor(productId))
            return;

        // A Replacement may be new to the call, so the page has not read it on its own.
        Products.TryAdd(productId, ordered);
        if (line is null)
            Order.Add(line = new OrderLine { ProductId = productId });
        if (Replacing is { } original && !line.Replaces.Contains(original.Id))
            line.Replaces.Add(original.Id);
        line.Quantity = Units.Format(quantity);
        line.Unit = unit;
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

    // The rep has just looked at what is on the call, so a note is most likely about one of those.
    private protected override IEnumerable<Guid> LikelyNoteProducts =>
        Stock.Where(line => !line.IsBlank).Select(line => line.ProductId);

    private protected override Task<IActionResult> ShowPageAsync(CancellationToken cancellationToken) =>
        ShowAsync(cancellationToken);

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

    /// <summary>What to say beside the order when its offers could not be read, or null.</summary>
    internal string? OffersProblem => Order.Count > 0 && Offers is null && Hub.CanRecord
        ? "The offers on this Order can't be shown right now. You will see them when you open the Draft."
        : null;

    /// <summary>The offers on the order and those within reach, or null without any to show.</summary>
    internal OfferSummary? ListOffers() => Offers is null
        ? null
        : new OfferSummary(
            Offers.Offers,
            Offers.WithinReach,
            missing => Url.Page(
                null, "Order", new { LocationId, productId = missing.Product!.Id }, null, null, $"order-{missing.Product.Id}"))
        {
            IsInForm = true
        };

    /// <summary>Says which offers use a line of the order.</summary>
    internal LineOfferNote[] DescribeOffers(OrderLine line) =>
        Offers is not null && Array.Find(Offers.Lines, used => used.ProductId == line.ProductId) is { } found
            ? LineOfferNote.ListFor(found.Offers, line.Amount, line.Unit, Offers.Offers)
            : [];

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

    internal static string CountField(int index) => CallFormHelpers.CountField(index);

    internal static string ReplacesField(int index) => $"{nameof(Order)}[{index}].{nameof(OrderLine.Replaces)}";

    /// <summary>The lines that saving the call would keep.</summary>
    internal IEnumerable<StockLine> Recorded =>
        Channel == Phone || FollowUpOf is not null ? Stock.Where(line => !line.IsOnlySuggested) : Stock;

    private void Validate()
    {
        CallValidation.CheckDetails(ModelState, Channel, PitchNotes);
        if (AsksVisitFor && Channel == InPerson && OneOffId is null && VisitFor != UsualVisit)
            ModelState.AddModelError(nameof(VisitFor), "Choose what this Call is for.");

        if (!HasRecordedContent())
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
            if (FindCountProblem(Stock[i]) is { } problem)
                ModelState.AddModelError(CountField(i), problem);

        ValidateNotes();
    }

    private bool HasRecordedContent() =>
        !string.IsNullOrWhiteSpace(PitchNotes) ||
        CompetitorNotes.Count > 0 ||
        ChosenOutcomes.Any() ||
        HasRangeChanges ||
        (Channel == InPerson ? Stock.Any(line => !line.IsBlank) : Recorded.Any());

    private string? FindCountProblem(StockLine line) =>
        CallValidation.CountProblem(line.Count, line.CountUnit,
            Channel == Phone && line is { IsBlank: true, IsSuggested: false } ? "Enter a count or tick Low." : null);

    internal static decimal? ReadCount(StockLine line) => Units.ReadCount(line.Count, line.CountUnit);

    private sealed record Wave1Reads(
        Task<ApiCallResult<RepLocationDto>> Hub,
        Task<ApiCallResult<RepProductDto[]>>? Products,
        Task<ApiCallResult<LowStockLevelDto[]>>? Levels,
        Task<ApiCallResult<RepProductDto[]>>? Linked,
        Task<ApiCallResult<RepCategoryDto[]>>? Categories,
        Task<ApiCallResult<RepRangeDto[]>>? NoteRanges,
        Task<ApiCallResult<RepProductMatchesDto>>? Found,
        Task<ApiCallResult<RepProductDto[]>>? New,
        Task<ApiCallResult<UnsavedOrderOffersDto>>? Offers);

    /// <param name="orderingId">The product to open the quantity popover for, if any.</param>
    /// <param name="replacesId">The product that the rep orders that one instead of, if any.</param>
    /// <param name="readsOffers">False for a caller that still changes the order, and then reads its offers itself.</param>
    private async Task<IActionResult> ShowAsync(
        CancellationToken cancellationToken, Guid? orderingId = null, Guid? replacesId = null, bool readsOffers = true)
    {
        bool isGet = HttpMethods.IsGet(Request.Method);
        Wave1Reads wave1 = StartWave1Tasks(isGet, replacesId is null ? orderingId : null, readsOffers, cancellationToken);
        await AwaitAllAsync(
            wave1.Hub, wave1.Products, wave1.Levels, wave1.Linked, wave1.Categories, wave1.NoteRanges, wave1.Found,
            wave1.New, wave1.Offers);

        (RepLocationDto? hub, IActionResult? hubFailure) = await ReadOrFailAsync(wave1.Hub);
        if (hubFailure is not null)
            return hubFailure;
        Hub = hub!;

        if (Hub.IsAssigned && await LoadAssignedAsync(cancellationToken) is { } assignedFailure)
            return assignedFailure;

        (Task<ApiCallResult<RepProductDto[]>>? productsTask, Task<ApiCallResult<LowStockLevelDto[]>>? levelsTask) =
            isGet ? await LoadGetProductsAndLevelsAsync(cancellationToken) : (wave1.Products, wave1.Levels);
        if (await ApplyWave1ResultsAsync(wave1, productsTask, levelsTask) is { } failure)
            return failure;

        SyncStockUnits();
        ApplyOrderingPopover(orderingId, replacesId);
        if (!IsReview)
            ClearMissingChoices();

        ForgetSentValues();
        return Page();
    }

    private Task<ApiCallResult<UnsavedOrderOffersDto>>? StartOffersTask(CancellationToken cancellationToken) =>
        Order.Count > 0 ? api.FindUnsavedOffersAsync(LocationId, OrderEntries, cancellationToken) : null;

    private OrderEntryDto[] OrderEntries =>
        [.. Order.Select(line => new OrderEntryDto(line.ProductId, line.Amount, line.Unit))];

    /// <param name="orderingId">The product to order, which is new to the call when an offer suggested it.</param>
    private Wave1Reads StartWave1Tasks(
        bool isGet, Guid? orderingId, bool readsOffers, CancellationToken cancellationToken)
    {
        Task<ApiCallResult<RepLocationDto>> hubTask = api.GetRepLocationAsync(LocationId, cancellationToken);
        Guid[] productIds = isGet ? [] : [.. ProductIds];
        Task<ApiCallResult<RepProductDto[]>>? productsTask = productIds.Length > 0
            ? api.GetRepProductsAsync(LocationId, productIds, cancellationToken)
            : null;
        Task<ApiCallResult<LowStockLevelDto[]>>? levelsTask = !isGet && !IsReview && Stock.Count > 0
            ? api.GetLowStockLevelsAsync(LocationId, Stock.Select(line => line.ProductId).Distinct(), cancellationToken)
            : null;
        Task<ApiCallResult<RepProductDto[]>>? linkedTask = isGet
            ? null
            : StartNoteProductsTask(productIds, cancellationToken);
        Task<ApiCallResult<RepCategoryDto[]>>? categoriesTask =
            !IsReview || CompetitorNotes.Any(note => note.CategoryId is not null)
                ? StartCategoriesTask(cancellationToken)
                : null;
        Task<ApiCallResult<RepProductMatchesDto>>? foundTask =
            !IsReview && (!string.IsNullOrWhiteSpace(ProductSearch) || ProductCategoryId is not null)
                ? api.FindRepProductsAsync(LocationId, ProductSearch, ProductCategoryId, null, ProductCursor, cancellationToken)
                : null;
        Task<ApiCallResult<RepProductDto[]>>? newTask = orderingId is { } id && !productIds.Contains(id)
            ? api.GetRepProductsAsync(LocationId, [id], cancellationToken)
            : null;
        return new Wave1Reads(
            hubTask, productsTask, levelsTask, linkedTask, categoriesTask, StartNoteRangesTask(cancellationToken), foundTask,
            newTask, readsOffers ? StartOffersTask(cancellationToken) : null);
    }

    private async Task<(Task<ApiCallResult<RepProductDto[]>>? Products, Task<ApiCallResult<LowStockLevelDto[]>>? Levels)>
        LoadGetProductsAndLevelsAsync(CancellationToken cancellationToken)
    {
        Guid[] productIds = [.. ProductIds];
        Task<ApiCallResult<RepProductDto[]>>? productsTask = productIds.Length > 0
            ? api.GetRepProductsAsync(LocationId, productIds, cancellationToken)
            : null;
        Task<ApiCallResult<LowStockLevelDto[]>>? levelsTask = !IsReview && Stock.Count > 0
            ? api.GetLowStockLevelsAsync(LocationId, Stock.Select(line => line.ProductId).Distinct(), cancellationToken)
            : null;
        await AwaitAllAsync(productsTask, levelsTask);
        return (productsTask, levelsTask);
    }

    private async Task<IActionResult?> ApplyWave1ResultsAsync(
        Wave1Reads wave1,
        Task<ApiCallResult<RepProductDto[]>>? productsTask,
        Task<ApiCallResult<LowStockLevelDto[]>>? levelsTask)
    {
        if (productsTask is not null)
        {
            (RepProductDto[]? products, IActionResult? failure) = await ReadOrFailAsync(productsTask);
            if (failure is not null)
                return failure;
            Products = products!.ToDictionary(product => product.Id);
        }

        if (wave1.New is not null)
        {
            (RepProductDto[]? added, IActionResult? failure) = await ReadOrFailAsync(wave1.New);
            if (failure is not null)
                return failure;
            foreach (RepProductDto product in added!)
                Products.TryAdd(product.Id, product);
        }

        if (levelsTask is not null)
            LowStockLevels = CallFormHelpers.ToLowStockMap(await levelsTask);

        if (await ApplyNoteProductsAsync(wave1.Linked) is { } linkedFailure)
            return linkedFailure;
        if (await ApplyCategoriesAsync(wave1.Categories) is { } categoriesFailure)
            return categoriesFailure;
        if (await ApplyNoteRangesAsync(wave1.NoteRanges) is { } rangesFailure)
            return rangesFailure;

        // The page works without the offers, so the rep can go on with the call when they cannot be read.
        if (wave1.Offers is not null)
            Offers = (await wave1.Offers).Value;

        if (wave1.Found is not null)
        {
            (RepProductMatchesDto? found, IActionResult? failure) = await ReadOrFailAsync(wave1.Found);
            if (failure is not null)
                return failure;
            Found = found;
        }

        return null;
    }

    // A count stays in the unit that the rep entered it in, even if the product's changes before the call is saved.
    private void SyncStockUnits()
    {
        foreach (StockLine line in Stock)
            if (line.Unit is null || string.IsNullOrWhiteSpace(line.Count))
                line.Unit = Products.GetValueOrDefault(line.ProductId)?.Measure.Unit ?? line.Unit;
    }

    // A product that the rep may no longer see or order has no popover. Its line says why.
    private void ApplyOrderingPopover(Guid? orderingId, Guid? replacesId)
    {
        if (orderingId is not { } id)
            return;

        Replacing = replacesId is { } originalId ? Products.GetValueOrDefault(originalId) : null;
        RepProductDto? wanted = Products.GetValueOrDefault(id) ?? Replacing?.FindReplacement(id);
        if (wanted is { IsOrderable: true })
            Ordering = wanted;
        else if (replacesId is not null || !ProductIds.Contains(id))
            ErrorMessage = "Nothing was added to the Draft Order, because that " +
                (replacesId is null ? "product" : "Replacement") + " can no longer be ordered here.";
    }

    private static Task AwaitAllAsync(params Task?[] tasks)
    {
        Task[] pending = [.. tasks.OfType<Task>()];
        return pending.Length > 1 ? Task.WhenAll(pending) : Task.CompletedTask;
    }

    private async Task<IActionResult?> LoadAssignedAsync(CancellationToken cancellationToken)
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
        await AwaitAllAsync(campaignsTask, oneOffsTask, rangesTask, startTask, suggestedTask);

        (CallCampaignDto[]? campaigns, IActionResult? campaignsFailure) = await ReadOrFailAsync(campaignsTask);
        if (campaignsFailure is not null)
            return campaignsFailure;
        Campaigns = campaigns!;

        (CallOneOffDto[]? oneOffs, IActionResult? oneOffsFailure) = await ReadOrFailAsync(oneOffsTask);
        if (oneOffsFailure is not null)
            return oneOffsFailure;
        OneOffs = oneOffs!;

        if (rangesTask is not null)
        {
            (ReviewedRangeDto[]? ranges, IActionResult? rangesFailure) = await ReadOrFailAsync(rangesTask);
            if (rangesFailure is not null)
                return rangesFailure;
            Ranges = ranges!;
        }

        if (startTask is not null)
        {
            (FollowUpStartDto? start, IActionResult? startFailure) = await ReadOrFailAsync(startTask);
            if (startFailure is not null)
                return startFailure;
            Original = start!.Original;
            SuggestOnNewForm(start.NotChecked);
        }
        else if (suggestedTask is not null)
        {
            (SuggestedStockDto? suggested, IActionResult? suggestedFailure) = await ReadOrFailAsync(suggestedTask);
            if (suggestedFailure is not null)
                return suggestedFailure;
            LastCheckedAt = suggested!.LastCheckedAt;
            SuggestOnNewForm(suggested.Items);
        }

        return null;
    }

    private void SuggestOnNewForm(SuggestedProductDto[] products)
    {
        Suggested = products.ToDictionary(product => product.Id);

        // Only a new form starts with the list. After that, the form says what the rep has kept.
        if (HttpMethods.IsGet(Request.Method))
            Stock = [.. products.Select(product => new StockLine { ProductId = product.Id, IsSuggested = true })];
    }
}

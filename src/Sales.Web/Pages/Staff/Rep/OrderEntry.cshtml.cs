using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>
///     Builds an order at one location and submits it. The rep can go on changing it here, or cancel it, until it is
///     accepted. Each change is stored at once, and the first one starts the draft. The address says which tab,
///     search and popover are open.
/// </summary>
public sealed class OrderEntryModel(RepClient api) : StaffDataPageModel
{
    public const string PadTab = "pad";
    public const string LowTab = "low";
    public const string ReviewTab = "review";

    /// <summary>A line as it was on the page that the rep submitted.</summary>
    public sealed class ReviewedLine
    {
        public Guid ProductId { get; set; }

        /// <summary>Text with a decimal point, whatever the server's language is.</summary>
        public string? Quantity { get; set; }

        /// <summary>Text with a decimal point, whatever the server's language is.</summary>
        public string? UnitPrice { get; set; }
    }

    /// <summary>An offer as it was on the page that the rep submitted.</summary>
    public sealed class ReviewedOffer
    {
        public int PromotionId { get; set; }

        /// <summary>Text with a decimal point, whatever the server's language is.</summary>
        public string? Quantity { get; set; }

        /// <summary>Text with a decimal point, whatever the server's language is.</summary>
        public string? Discount { get; set; }
    }

    /// <summary>A quantity break as the popover showed it, as text with a decimal point.</summary>
    public sealed class SeenBreak
    {
        public string? FromQuantity { get; set; }
        public string? Price { get; set; }
    }

    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }

    /// <summary>Null until the first product starts the order.</summary>
    [BindProperty(SupportsGet = true)] public int? OrderId { get; set; }

    /// <summary>
    ///     The Master Location that ordered it, when the rep can go back there to the Orders for its other branches. The page
    ///     sends it along, because an order that is gone can no longer say.
    /// </summary>
    [BindProperty] public int? MasterId { get; set; }

    [BindProperty(SupportsGet = true)] public string? Tab { get; set; }
    [BindProperty(SupportsGet = true)] public string? Search { get; set; }
    [BindProperty(SupportsGet = true)] public int? CategoryId { get; set; }

    /// <summary>The Range that the order pad is narrowed to.</summary>
    [BindProperty(SupportsGet = true)] public int? RangeId { get; set; }

    /// <summary>The Specialist brand that the order pad is narrowed to.</summary>
    [BindProperty(SupportsGet = true)] public int? BrandId { get; set; }

    /// <summary>The last product on the previous page, as an opaque cursor.</summary>
    [BindProperty(SupportsGet = true)] public string? Cursor { get; set; }

    /// <summary>The product whose quantity popover is open.</summary>
    [BindProperty(SupportsGet = true)] public Guid? ProductId { get; set; }

    /// <summary>The product that the popover's one is ordered instead of, when the rep chose it as a Replacement.</summary>
    [BindProperty(SupportsGet = true)] public Guid? Replaces { get; set; }

    /// <summary>The product on the order whose Price Override is open, under Review order.</summary>
    [BindProperty(SupportsGet = true)] public Guid? PriceFor { get; set; }

    /// <summary>The product whose popover for giving it free of charge is open.</summary>
    [BindProperty(SupportsGet = true)] public Guid? FreeFor { get; set; }

    /// <summary>Whether the rep is asked to confirm that the order should be deleted or cancelled.</summary>
    [BindProperty(SupportsGet = true)] public bool Confirm { get; set; }

    /// <summary>Whether the page that the rep sent showed a pending order, so that it changes no other kind.</summary>
    [BindProperty] public bool WasPending { get; set; }

    /// <summary>The price for one that the popover showed, as text with a decimal point.</summary>
    [BindProperty] public string? SeenPrice { get; set; }

    /// <summary>The quantity breaks that the popover showed, smallest quantity first.</summary>
    [BindProperty] public List<SeenBreak> SeenBreaks { get; set; } = [];

    /// <summary>Sent with the first product, so that sending it twice starts one order.</summary>
    [BindProperty] public Guid SubmissionId { get; set; }

    [BindProperty] public string? OrderQuantity { get; set; }

    /// <summary>The unit that the popover asked for the quantity in.</summary>
    [BindProperty] public string? OrderUnit { get; set; }

    /// <summary>The Price Override that the rep entered, as they typed it.</summary>
    [BindProperty] public string? OverridePrice { get; set; }

    [BindProperty] public string? OverrideReason { get; set; }

    [BindProperty] public bool IsFlagged { get; set; }

    [BindProperty] public string? FlagNote { get; set; }

    [BindProperty] public List<ReviewedLine> Reviewed { get; set; } = [];

    /// <summary>The offers that applied on the page that the rep submitted.</summary>
    [BindProperty] public List<ReviewedOffer> ReviewedOffers { get; set; } = [];

    /// <summary>Shown on the location's page, which reads the same entry.</summary>
    [TempData] public string? StatusMessage { get; set; }

    /// <summary>Shown on the location's page, or on the order's own when that can no longer be changed.</summary>
    [TempData] public string? ProblemMessage { get; set; }

    /// <summary>What to say about the offers that the rep's last change took off the order.</summary>
    [TempData] public string[]? LostOffers { get; set; }

    public string? ErrorMessage { get; private set; }
    public DraftOrderDto Order { get; private set; } = null!;
    public RepCategoryDto[] Categories { get; private set; } = [];
    public RepRangeDto[] Ranges { get; private set; } = [];

    /// <summary>
    ///     What the order pad lists, or null on the other tabs. Only a search by name or code finds Unavailable
    ///     products, so that the rep learns why. Those that are coming back are always listed.
    /// </summary>
    public RepProductMatchesDto? Found { get; private set; }

    /// <summary>Whether the order pad lists only the products that match what the rep chose or typed.</summary>
    internal bool IsNarrowed =>
        !string.IsNullOrWhiteSpace(Search) || CategoryId is not null || RangeId is not null || BrandId is not null;

    /// <summary>
    ///     The Agreed Ranges to list above the other products. While the rep narrows the order pad, those without a match
    ///     are left out.
    /// </summary>
    internal AgreedProductsDto[] AgreedSections =>
        [.. (Found?.Agreed ?? []).Where(range => !IsNarrowed || range.Items.Length > 0)];

    /// <summary>The open popover, or null when it is closed.</summary>
    public QuantityPopover? Popover { get; private set; }

    /// <summary>The line whose Price Override is open, or null when none is.</summary>
    public DraftOrderLineDto? PriceLine { get; private set; }

    /// <summary>The open popover for giving a product free of charge, or null when it is closed.</summary>
    public FreePopover? Free { get; private set; }

    internal const string FixedPriceKind = "fixed price";

    private const string UnfinishedMessage = "Saving did not finish. Try again. The product will be added only once.";
    private static readonly string FullMessage = $"An Order can have up to {CallLimits.MaxOrderLines} products.";

    public decimal Total => Order.Lines.Sum(line => line.Total ?? 0m) - Order.Offers.Sum(offer => offer.Discount);

    /// <summary>The offers that apply, which are what the rep reviews and submits.</summary>
    internal DraftOrderOfferDto[] AppliedOffers => [.. Order.Offers.Where(offer => offer.Quantity > 0m)];

    /// <summary>The lines that the rep put on the order, without what offers give free.</summary>
    internal DraftOrderLineDto[] OwnLines => [.. Order.Lines.Where(line => !line.IsReward)];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        SubmissionId = Guid.CreateVersion7();
        return ShowAsync(cancellationToken);
    }

    /// <summary>Puts the popover's product on the order, or changes how much of it is ordered.</summary>
    public async Task<IActionResult> OnPostSetAsync(CancellationToken cancellationToken)
    {
        if (ProductId is not { } productId || (OrderId is null && SubmissionId == Guid.Empty))
            return BadRequest();

        if (Units.Read(OrderQuantity) is not { } quantity)
            return await ShowQuantityProblemAsync(cancellationToken) ?? Page();

        var line = new OrderEntryDto(productId, quantity, OrderUnit ?? Units.Each);
        ApiCallResult<ChangedOrderDto> result = await ReadAccessAsync(OrderId is { } orderId
            ? api.SetOrderLineAsync(
                new SeenOrder(LocationId, orderId, WasPending), line, ReadSeenPrice(quantity), Replaces, cancellationToken)
            : api.StartOrderAsync(LocationId, SubmissionId, line, Replaces, cancellationToken));
        if (result.Value is { } changed)
            return ShowAgain(changed, Replaces ?? productId);

        // Trying again from the same popover sends the same submission id, so it cannot start a second order.
        if (result.StatusCode is null or >= HttpStatusCode.InternalServerError)
        {
            ModelState.AddModelError(nameof(OrderQuantity), UnfinishedMessage);
            return await ShowAsync(cancellationToken);
        }

        // The API refuses a quantity that the product can have only when the order can hold no more products.
        if (result.StatusCode == HttpStatusCode.BadRequest &&
            await ShowQuantityProblemAsync(cancellationToken) is { } page)
            return page;
        if (result.StatusCode == HttpStatusCode.BadRequest)
            ErrorMessage = FullMessage;
        if (result.StatusCode == HttpStatusCode.PreconditionFailed)
            ErrorMessage = "Nothing was saved, because the price of the product or how it is sold changed after this page opened. " +
                "Check them now, then add it again.";

        IActionResult failure = await ShowFailureAsync(result.StatusCode, "Nothing was saved.", cancellationToken);
        if (failure is PageResult && result.StatusCode == HttpStatusCode.UnprocessableEntity &&
            FindLine(productId)?.Product is { IsOrderable: false } product)
            ErrorMessage = $"Nothing was saved. {product.Name} is {product.AvailabilityText}: {product.UnavailableReason}. " +
                "You can lower its quantity but not raise it.";
        return failure;
    }

    public async Task<IActionResult> OnPostRemoveAsync(CancellationToken cancellationToken)
    {
        if (ProductId is not { } productId || OrderId is not { } orderId)
            return BadRequest();

        ApiCallResult<ChangedOrderDto> result = await ReadAccessAsync(
            api.RemoveOrderLineAsync(new SeenOrder(LocationId, orderId, WasPending), productId, cancellationToken));

        return result.Value is null
            ? await ShowNotRemovedAsync(result.StatusCode, cancellationToken)
            : ShowAgain(result.Value, productId);
    }

    /// <summary>Gives the popover's product free of charge, or changes how much. It applies at once.</summary>
    public async Task<IActionResult> OnPostFreeAsync(CancellationToken cancellationToken)
    {
        if (FreeFor is not { } productId || (OrderId is null && SubmissionId == Guid.Empty))
            return BadRequest();
        if (Units.Read(OrderQuantity) is not { } quantity)
            return await ShowFreeProblemAsync(cancellationToken) ?? Page();

        var line = new OrderEntryDto(productId, quantity, OrderUnit ?? Units.Each);
        ApiCallResult<ChangedOrderDto> result = await ReadAccessAsync(OrderId is { } orderId
            ? api.SetFreeLineAsync(new SeenOrder(LocationId, orderId, WasPending), line, cancellationToken)
            : api.StartFreeOrderAsync(LocationId, SubmissionId, line, cancellationToken));
        if (result.Value is { } changed)
            return ShowAgain(changed, productId, isFree: true);

        if (result.StatusCode is null or >= HttpStatusCode.InternalServerError)
        {
            ModelState.AddModelError(nameof(OrderQuantity), UnfinishedMessage);
            return await ShowAsync(cancellationToken);
        }

        // The API compares the quantity with the product and with what is left this month now, and so does the page.
        if (result.StatusCode == HttpStatusCode.BadRequest)
        {
            if (await ShowFreeProblemAsync(cancellationToken) is { } page)
                return page;
            ErrorMessage = Free is not null
                ? FullMessage
                : "Nothing was saved, because the product is not being discontinued any more or you have nothing left to give this month.";
        }

        if (result.StatusCode == HttpStatusCode.PreconditionFailed)
            ErrorMessage = "Nothing was saved, because how the product is sold changed after this page opened. " +
                "Check it now, then try again.";
        return await ShowFailureAsync(result.StatusCode, "Nothing was saved.", cancellationToken);
    }

    /// <summary>Takes back what the rep gives of a product free of charge.</summary>
    public async Task<IActionResult> OnPostRemoveFreeAsync(CancellationToken cancellationToken)
    {
        if (FreeFor is not { } productId || OrderId is not { } orderId)
            return BadRequest();

        ApiCallResult<ChangedOrderDto> result = await ReadAccessAsync(
            api.RemoveFreeLineAsync(new SeenOrder(LocationId, orderId, WasPending), productId, cancellationToken));
        return result.Value is null
            ? await ShowNotRemovedAsync(result.StatusCode, cancellationToken)
            : ShowAgain(result.Value, productId);
    }

    /// <summary>Gives a product on the order the lower price that the rep entered. It applies at once.</summary>
    public async Task<IActionResult> OnPostOverrideAsync(CancellationToken cancellationToken)
    {
        if (PriceFor is not { } productId || OrderId is not { } orderId)
            return BadRequest();

        string reason = OverrideReason?.Trim() ?? string.Empty;
        if (Units.Read(OverridePrice) is not { } price || !CatalogLimits.IsPrice(price) ||
            reason.Length is 0 or > CallLimits.MaxOverrideReasonLength)
            return await ShowOverrideProblemsAsync(cancellationToken) ?? Page();

        ApiCallResult<ChangedOrderDto> result = await ReadAccessAsync(api.OverridePriceAsync(
            new SeenOrder(LocationId, orderId, WasPending), productId, price, reason, cancellationToken));
        if (result.Value is { } changed)
            return ShowAgain(changed, productId);

        // The API compares the price with what the line costs and with the allowance now, and so does the page.
        if (result.StatusCode == HttpStatusCode.BadRequest &&
            await ShowOverrideProblemsAsync(cancellationToken) is { } page)
            return page;
        if (result.StatusCode == HttpStatusCode.BadRequest && FindLine(productId) is { IsInOffer: true })
            ErrorMessage = $"The price was not changed. {DraftOrderLineDto.InOfferText}";
        if (result.StatusCode == HttpStatusCode.PreconditionFailed)
            ErrorMessage = "The price was not changed, because the product was taken off the Order or is sold differently now.";
        return await ShowFailureAsync(result.StatusCode, "The price was not changed.", cancellationToken);
    }

    /// <summary>Gives a product on the order back the price that it has without the rep's lower one.</summary>
    public async Task<IActionResult> OnPostRemoveOverrideAsync(CancellationToken cancellationToken)
    {
        if (PriceFor is not { } productId || OrderId is not { } orderId)
            return BadRequest();

        ApiCallResult<ChangedOrderDto> result = await ReadAccessAsync(api.RemoveOverrideAsync(
            new SeenOrder(LocationId, orderId, WasPending), productId, cancellationToken));
        return result.Value is null
            ? await ShowFailureAsync(result.StatusCode, "The Price Override was not removed.", cancellationToken)
            : ShowAgain(result.Value, productId);
    }

    public async Task<IActionResult> OnPostFlagAsync(CancellationToken cancellationToken)
    {
        if (OrderId is not { } orderId)
            return BadRequest();

        string? note = IsFlagged && !string.IsNullOrWhiteSpace(FlagNote) ? FlagNote.Trim() : null;
        if (note?.Length > CallLimits.MaxOrderFlagNoteLength)
        {
            ModelState.AddModelError(nameof(FlagNote),
                $"Enter a note of up to {CallLimits.MaxOrderFlagNoteLength} characters.");
            return await ShowAsync(cancellationToken);
        }

        ApiCallResult<ChangedOrderDto> result = await ReadAccessAsync(
            api.SetOrderFlagAsync(new SeenOrder(LocationId, orderId, WasPending), IsFlagged, note, cancellationToken));
        if (result.Value is not null)
        {
            StatusMessage = IsFlagged ? "Flagged this Order for Head Office." : "Removed the Head Office flag.";
            return RedirectToPage("./OrderEntry", AtTab(ReviewTab));
        }

        if (result.StatusCode == HttpStatusCode.BadRequest)
        {
            ModelState.AddModelError(nameof(FlagNote),
                $"Enter a note of up to {CallLimits.MaxOrderFlagNoteLength} characters.");
            return await ShowAsync(cancellationToken);
        }

        return await ShowFailureAsync(result.StatusCode, "The flag was not saved.", cancellationToken);
    }

    /// <summary>Submits the order as the rep reviewed it. Submitting it twice is safe.</summary>
    public async Task<IActionResult> OnPostSubmitAsync(CancellationToken cancellationToken)
    {
        if (OrderId is not { } orderId || Reviewed.Count == 0)
            return BadRequest();
        List<ReviewedLineDto> lines = [];
        foreach (ReviewedLine line in Reviewed)
        {
            if (ReadPrice(line.UnitPrice) is not { } price || Units.Read(line.Quantity) is not { } quantity)
                return BadRequest();
            lines.Add(new ReviewedLineDto(line.ProductId, quantity, price));
        }

        List<ReviewedOfferDto> offers = [];
        foreach (ReviewedOffer offer in ReviewedOffers)
        {
            if (Units.Read(offer.Quantity) is not { } quantity || ReadPrice(offer.Discount) is not { } discount)
                return BadRequest();
            offers.Add(new ReviewedOfferDto(offer.PromotionId, quantity, discount));
        }

        ApiCallResult<ChangedOrderDto> result = await ReadAccessAsync(
            api.SubmitOrderAsync(LocationId, orderId, lines, offers, cancellationToken));
        if (result.Value is not null)
        {
            StatusMessage = $"Order {orderId} submitted. It is Pending until the next order cut-off, and you can edit or cancel it until then.";
            return GoBack();
        }

        if (result.StatusCode == HttpStatusCode.PreconditionFailed)
            ErrorMessage = "The Order was not submitted, because it, its prices or its offers changed after this page opened. " +
                "Check it as it is now, then submit it.";
        return await ShowFailureAsync(result.StatusCode, "The Order was not submitted.", cancellationToken);
    }

    /// <summary>Cancels a pending order. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostCancelAsync(CancellationToken cancellationToken)
    {
        if (OrderId is not { } orderId)
            return BadRequest();

        ApiCallResult<ChangedOrderDto> result = await ReadAccessAsync(
            api.CancelOrderAsync(LocationId, orderId, cancellationToken));
        return result.Value is null
            ? await ShowFailureAsync(result.StatusCode, "The Order was not cancelled.", cancellationToken)
            : Leave($"Order {orderId} cancelled.");
    }

    /// <summary>Deletes a draft. Sending it twice is safe, because an order that is gone already is what was asked.</summary>
    public async Task<IActionResult> OnPostDeleteAsync(CancellationToken cancellationToken)
    {
        if (OrderId is not { } orderId)
            return BadRequest();

        ApiCallResult<ChangedOrderDto> result = await ReadAccessAsync(
            api.DeleteOrderAsync(LocationId, orderId, cancellationToken));
        return result.Value is null && result.StatusCode != HttpStatusCode.NotFound
            ? await ShowFailureAsync(result.StatusCode, "The Order was not deleted.", cancellationToken)
            : Leave($"Order {orderId} deleted.");
    }

    /// <summary>Finds the line of a product that the customer pays for.</summary>
    internal DraftOrderLineDto? FindLine(Guid productId) =>
        Array.Find(Order.Lines, line => line.ProductId == productId && line is { IsFree: false, IsReward: false });

    /// <summary>Finds the line of a product that is free of charge.</summary>
    internal DraftOrderLineDto? FindFreeLine(Guid productId) =>
        Array.Find(Order.Lines, line => line.ProductId == productId && line.IsFree);

    /// <summary>How much of a product is on the order, such as "6 and 2 free", or null when there is none.</summary>
    internal string? DescribeQuantity(Guid productId)
    {
        string? free = FindFreeLine(productId) is { } line ? $"{line.QuantityText} free" : null;
        return FindLine(productId)?.QuantityText is { } paid ? free is null ? paid : $"{paid} and {free}" : free;
    }

    /// <summary>
    ///     Whether the rep can open the popover for giving a product free of charge: it is being discontinued and enough of
    ///     this month's allowance is left for some of it, or it is on the order free of charge already.
    /// </summary>
    internal bool CanGiveFree(RepProductDto product) =>
        FindFreeLine(product.Id) is not null ||
        (product.IsDiscontinuing && Order.FreeRemaining >= product.Measure.Minimum);

    /// <summary>
    ///     The price of a product for how much of it is on the order. It is for the product alone when it is not on the
    ///     order, was added in another unit, or has a price that a new quantity no longer changes. A Price Override counts
    ///     as the price of one, so that a quantity break is compared with what the customer pays.
    /// </summary>
    internal LinePrice PriceDraftLine(RepProductDto product) =>
        !Order.IsPending && FindLine(product.Id) is { } line && line.Unit == product.Measure.Unit
            ? new LinePrice(ApplyOverride(product, line), line.Quantity) { Offers = DescribeOffers(line) }
            : new LinePrice(product);

    /// <summary>
    ///     What a product costs on the order, for how much of it is there. It is for the product alone when it is not on
    ///     the order, or was added in another unit.
    /// </summary>
    internal LinePrice PriceOnOrder(RepProductDto product) => FindLine(product.Id) switch
    {
        { Total: { } total } line when Order.IsPending =>
            new LinePrice(product, line.Quantity, total)
            {
                FixedText = DescribeFixedPrice(line), Offers = DescribeOffers(line)
            },
        { Total: { } total } line => new LinePrice(product, line.Quantity, total, line.ActiveOverride?.Price)
        {
            Offers = DescribeOffers(line)
        },
        _ => new LinePrice(product)
    };

    /// <summary>Says which offers use a line, and how much of it when that is not everything.</summary>
    internal LineOfferNote[] DescribeOffers(DraftOrderLineDto line)
    {
        const string unnamed = "Part of an offer on this Order";
        if (line is { IsInOffer: true, Offers.Length: 0 })
            return [new LineOfferNote(unnamed, null)];

        return Array.ConvertAll(line.Offers, used =>
        {
            PromotionTermsDto? terms = Array.Find(Order.Offers, offer => offer.PromotionId == used.PromotionId)?.Terms;
            string text = terms is null ? unnamed : $"Offer: {terms.Name}";
            return new LineOfferNote(
                used.Quantity < line.Quantity ? $"{text}, on {Units.Format(used.Quantity)} of {line.QuantityText}" : text,
                terms);
        });
    }

    /// <summary>Says what a line on a submitted order costs for one, such as "12 at €2.00 each (fixed price)".</summary>
    internal static string DescribeFixedPrice(DraftOrderLineDto line)
    {
        string source = line is { Override: not null, ResolvedPrice: { } before }
            ? $"your Price Override, instead of {before:C}"
            : FixedPriceKind;
        return $"{line.QuantityText} at {Units.RateText(line.UnitPrice!.Value, line.Unit)} ({source})";
    }

    private static RepProductDto ApplyOverride(RepProductDto product, DraftOrderLineDto line) =>
        line.ActiveOverride is { } lower && line.Unit == product.Measure.Unit ? product.WithOverride(lower.Price) : product;

    /// <summary>What replaces a product on the page, ready to order.</summary>
    internal ReplacementList ListReplacements(RepProductDto product) => new(
        product,
        id => FindLine(id)?.QuantityText,
        id => Url.Page("./OrderEntry", Here(id, replaces: product.Id)))
    {
        FindPrice = PriceOnOrder
    };

    /// <summary>
    ///     What is on the order instead of a low product, such as "Suncream 200ml, 6", or null when nothing is. A
    ///     product that the rep may no longer see is left out.
    /// </summary>
    internal string? DescribeReplacements(LowProductDto low) =>
        low.ReplacementIds.Select(FindLine).OfType<DraftOrderLineDto>()
            .Where(line => line.Product is not null)
            .Select(line => $"{line.Product!.Name}, {line.QuantityText}")
            .ToArray() is { Length: > 0 } replacements
            ? string.Join("; ", replacements)
            : null;

    /// <summary>The route values that keep the rep where they are, with the popover open for a product or closed.</summary>
    /// <param name="replaces">The product that the popover's one is ordered instead of, if any.</param>
    internal Dictionary<string, string> Here(Guid? productId = null, Guid? replaces = null) =>
        HereAt(Cursor, productId, replaces);

    /// <summary>The route values for a specific page cursor on the current search.</summary>
    internal Dictionary<string, string> HereAt(string? cursor, Guid? productId = null, Guid? replaces = null)
    {
        Dictionary<string, string> values = AtTab(Tab ?? PadTab);
        if (!string.IsNullOrWhiteSpace(Search))
            values["search"] = Search;
        if (CategoryId is { } categoryId)
            values["categoryId"] = categoryId.ToString(CultureInfo.InvariantCulture);
        if (RangeId is { } rangeId)
            values["rangeId"] = rangeId.ToString(CultureInfo.InvariantCulture);
        if (BrandId is { } brandId)
            values["brandId"] = brandId.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(cursor))
            values["cursor"] = cursor;
        if (productId is { } id)
            values["productId"] = id.ToString();
        if (replaces is { } originalId)
            values["replaces"] = originalId.ToString();
        return values;
    }

    /// <summary>
    ///     The route values that open the popover for a product that an offer still needs. One that is not on the order is
    ///     found on the order pad by its code.
    /// </summary>
    internal Dictionary<string, string> At(MissingProductDto missing)
    {
        NamedProductDto product = missing.Product!;
        if (missing.IsOnOrder)
            return Here(product.Id);

        Dictionary<string, string> values = AtTab(PadTab);
        values["search"] = product.Sku;
        values["productId"] = product.Id.ToString();
        return values;
    }

    /// <summary>The route values of a tab. A missing order id is left out, because an empty one makes no address.</summary>
    internal Dictionary<string, string> AtTab(string tab)
    {
        var values = new Dictionary<string, string>
        {
            ["locationId"] = LocationId.ToString(CultureInfo.InvariantCulture), ["tab"] = tab
        };
        if (OrderId is { } orderId)
            values["orderId"] = orderId.ToString(CultureInfo.InvariantCulture);
        return values;
    }

    /// <summary>The price that the popover showed for a quantity.</summary>
    private decimal? ReadSeenPrice(decimal quantity) =>
        ReadPrice(SeenBreaks.FindLast(step => Units.Read(step.FromQuantity) <= quantity)?.Price ?? SeenPrice);

    private static decimal? ReadPrice(string? text) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal price)
            ? price
            : null;

    /// <summary>
    ///     Shows the popover again with what is wrong with the quantity. Returns null when nothing is, or when the
    ///     product is no longer on the page.
    /// </summary>
    private async Task<IActionResult?> ShowQuantityProblemAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await ShowAsync(cancellationToken);
        if (page is not PageResult)
            return page;
        if (Popover?.Product.Measure.FindProblem(Units.Read(OrderQuantity)) is not { } problem)
            return null;

        ModelState.AddModelError(nameof(OrderQuantity), problem);
        return page;
    }

    /// <summary>
    ///     Shows the popover for giving a product free of charge again with what is wrong with the quantity. Returns null
    ///     when nothing is, or when it can no longer be open.
    /// </summary>
    private async Task<IActionResult?> ShowFreeProblemAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await ShowAsync(cancellationToken);
        if (page is not PageResult)
            return page;
        if (Free?.FindProblem(Units.Read(OrderQuantity)) is not { } problem)
            return null;

        ModelState.AddModelError(nameof(OrderQuantity), problem);
        return page;
    }

    /// <summary>
    ///     Shows the open Price Override again with what is wrong with it. Returns null when nothing is, or when it can no
    ///     longer be open.
    /// </summary>
    private async Task<IActionResult?> ShowOverrideProblemsAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await ShowAsync(cancellationToken);
        if (page is not PageResult)
            return page;
        if (PriceLine is not { } line)
            return null;

        if (line.FindPriceProblem(Units.Read(OverridePrice)) is { } problem)
            ModelState.AddModelError(nameof(OverridePrice), problem);
        if (string.IsNullOrWhiteSpace(OverrideReason))
            ModelState.AddModelError(nameof(OverrideReason), "Give a reason, such as \"Match local competitor\".");
        else if (OverrideReason.Trim().Length > CallLimits.MaxOverrideReasonLength)
            ModelState.AddModelError(
                nameof(OverrideReason), $"Shorten the reason to {CallLimits.MaxOverrideReasonLength} characters.");
        return ModelState.IsValid ? null : page;
    }

    private RedirectToPageResult Leave(string message)
    {
        StatusMessage = message;
        return GoBack();
    }

    private RedirectToPageResult GoBack() => RedirectToPage("./LocationHub", new { LocationId = MasterId ?? LocationId });

    // The rep comes back to the product that they changed, or to the offers when the change took any away.
    private RedirectToPageResult ShowAgain(ChangedOrderDto changed, Guid productId, bool isFree = false)
    {
        OrderId = changed.Id;
        if (changed.LostOffers is { Length: > 0 } lost)
        {
            LostOffers = Array.ConvertAll(lost, offer => offer.LostText);
            return RedirectToPage(null, null, Here(), "offers");
        }

        return RedirectToPage(null, null, Here(), $"{(isFree && Tab == ReviewTab ? "free" : "product")}-{productId}");
    }

    private Task<IActionResult> ShowNotRemovedAsync(HttpStatusCode? status, CancellationToken cancellationToken)
    {
        // The API refuses this only for the last line on a submitted order.
        if (status == HttpStatusCode.BadRequest)
        {
            ErrorMessage = "The product was not removed, because a submitted Order needs at least one. " +
                "Cancel the Order if nothing on it is wanted.";
            Confirm = true;
        }

        return ShowFailureAsync(status, "The product was not removed.", cancellationToken);
    }

    private async Task<IActionResult> ShowFailureAsync(
        HttpStatusCode? status, string whatFailed, CancellationToken cancellationToken)
    {
        switch (status)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound:
                return StaffAccessFilter.Failure(status);
            case HttpStatusCode.Conflict:
                return Close(whatFailed);
        }

        ErrorMessage ??= status == HttpStatusCode.UnprocessableEntity
            ? $"{whatFailed} Something on this page is no longer available to you."
            : $"{whatFailed} Try again. Doing it twice is safe.";
        ProductId = null;
        PriceFor = null;
        FreeFor = null;
        return await ShowAsync(cancellationToken);
    }

    // The location's own page says whose it is now and what state its orders are in.
    private RedirectToPageResult Close(string whatFailed)
    {
        ProblemMessage = $"{whatFailed} It was submitted, accepted or cancelled after the page opened, or this Location was closed for good or is no longer assigned to you.";
        return RedirectToPage("./LocationHub", new { LocationId });
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        if (Search?.Length > CatalogLimits.MaxNameLength)
            return BadRequest();
        if (Tab is not (LowTab or ReviewTab))
            Tab = PadTab;

        int? requestedBrandId = BrandId;
        Task<ApiCallResult<DraftOrderDto>> orderTask =
            api.GetDraftOrderAsync(LocationId, OrderId, cancellationToken);
        Task<ApiCallResult<RepCategoryDto[]>>? categoriesTask = null;
        Task<ApiCallResult<RepRangeDto[]>>? rangesTask = null;
        Task<ApiCallResult<RepProductMatchesDto>>? foundTask = null;
        if (Tab == PadTab)
        {
            categoriesTask = api.GetRepCategoriesAsync(cancellationToken);
            rangesTask = api.GetRepRangesAsync(cancellationToken);
            foundTask = api.FindRepProductsAsync(
                LocationId,
                Search,
                CategoryId,
                RangeId,
                Cursor,
                cancellationToken,
                excludeUnavailable: string.IsNullOrWhiteSpace(Search),
                brandId: requestedBrandId,
                separateAgreed: true);
            await Task.WhenAll(orderTask, categoriesTask, rangesTask, foundTask);
        }

        ApiCallResult<DraftOrderDto> order = RecordAccess(await orderTask);
        if (order.StatusCode == HttpStatusCode.Conflict && OrderId is { } closedId)
        {
            ProblemMessage = $"You can no longer change Order {closedId}, because it is on hold, accepted, rejected or cancelled.";
            return RedirectToPage("./SavedOrder", new { LocationId, orderId = closedId });
        }

        if (order.StatusCode == HttpStatusCode.Conflict)
        {
            ProblemMessage = "You can take a new Order only at an open Location that is assigned to you.";
            return RedirectToPage("./LocationHub", new { LocationId });
        }

        if (order.Value is null)
            return StaffAccessFilter.Failure(order.StatusCode);
        Order = order.Value;
        MasterId = Order.OrderedBy is { CanOpen: true } master ? master.Id : null;
        if (ModelState.GetFieldValidationState(nameof(FlagNote)) != ModelValidationState.Invalid)
        {
            IsFlagged = Order.IsFlagged;
            FlagNote = Order.FlagNote;
        }

        // The rep may have stopped being a Specialist for the brand since the page opened.
        if (!Order.SpecialistBrands.Any(brand => brand.Id == BrandId))
        {
            BrandId = null;
            ModelState.Remove(nameof(BrandId));
        }

        // A rep who cannot edit the order came to delete it.
        if (!Order.CanEdit)
        {
            Confirm = true;
            return Page();
        }

        if (Tab == PadTab)
        {
            ApiCallResult<RepCategoryDto[]> categories = RecordAccess(await categoriesTask!);
            if (categories.Value is null)
                return StaffAccessFilter.Failure(categories.StatusCode);
            ApiCallResult<RepRangeDto[]> ranges = RecordAccess(await rangesTask!);
            if (ranges.Value is null)
                return StaffAccessFilter.Failure(ranges.StatusCode);
            ApiCallResult<RepProductMatchesDto> found = BrandId == requestedBrandId
                ? RecordAccess(await foundTask!)
                : await ReadAccessAsync(api.FindRepProductsAsync(
                    LocationId,
                    Search,
                    CategoryId,
                    RangeId,
                    Cursor,
                    cancellationToken,
                    excludeUnavailable: string.IsNullOrWhiteSpace(Search),
                    brandId: null,
                    separateAgreed: true));
            if (found.Value is null)
                return StaffAccessFilter.Failure(found.StatusCode);
            Categories = categories.Value;
            Ranges = ranges.Value;
            Found = found.Value;
        }

        if (ProductId is { } productId)
        {
            LowProductDto? low = Array.Find(Order.Low?.Items ?? [], item => item.Product.Id == productId);
            DraftOrderLineDto? line = FindLine(productId);
            RepProductDto? original = Replaces is { } originalId ? FindShown(originalId) : null;
            RepProductDto? product = FindShown(productId) ?? original?.FindReplacement(productId);

            // A product that is not on this tab has no popover, for example after its permission was removed. Neither
            // has one that can no longer be ordered, unless it is on the order already.
            if (product is not null && (line is not null || product.IsOrderable))
            {
                RepProductDto priced = line is null ? product
                    : !Order.IsPending ? ApplyOverride(product, line)
                    : line.UnitPrice is { } price ? product with { UnitPrice = price }
                    : product;
                Popover = new QuantityPopover(
                    priced,
                    low?.StockText,
                    HttpMethods.IsPost(Request.Method)
                        ? OrderQuantity
                        : line is null || line.Unit != product.Measure.Unit ? null : Units.Format(line.Quantity),
                    original,
                    !Order.IsPending && priced.UnitPrice < product.UnitPrice ? priced.UnitPrice : null,
                    Order.IsPending && line is not null)
                {
                    IsInOffer = line is { IsInOffer: true }
                };
            }
        }
        else if (PriceFor is { } priceFor && Tab == ReviewTab && FindLine(priceFor) is { CanOverride: true } priceLine)
        {
            PriceLine = priceLine;
            if (HttpMethods.IsGet(Request.Method) && priceLine.Override is { } current)
                (OverridePrice, OverrideReason) = (current.Price.ToString("0.00", CultureInfo.InvariantCulture), current.Reason);
        }

        else if (FreeFor is { } freeFor &&
                 (FindFreeLine(freeFor)?.Product ?? FindShown(freeFor)) is { } given && CanGiveFree(given))
        {
            DraftOrderLineDto? line = FindFreeLine(freeFor);
            Free = new FreePopover(
                given,
                line?.MostFree ?? Order.FreeRemaining,
                HttpMethods.IsPost(Request.Method)
                    ? OrderQuantity
                    : line is null || line.Unit != given.Measure.Unit ? null : Units.Format(line.Quantity),
                line is not null);
        }

        return Page();

        // The order comes first, because a line on a pending order keeps how it is sold.
        RepProductDto? FindShown(Guid id) =>
            FindLine(id)?.Product ??
            Array.Find(Order.Low?.Items ?? [], item => item.Product.Id == id)?.Product ??
            Array.Find([.. (Found?.Agreed ?? []).SelectMany(range => range.Items), .. Found?.Items ?? []], item => item.Id == id);
    }
}

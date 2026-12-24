using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>
///     Builds an order at one location and submits it. Each change is stored at once, and the first one starts the
///     draft. The address says which tab, search and popover are open.
/// </summary>
public sealed class OrderEntryModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    public const string PadTab = "pad";
    public const string LowTab = "low";
    public const string ReviewTab = "review";

    /// <summary>A line as it was on the page that the rep submitted.</summary>
    public sealed class ReviewedLine
    {
        public Guid ProductId { get; set; }
        public int Quantity { get; set; }

        /// <summary>Text with a decimal point, whatever the server's language is.</summary>
        public string? UnitPrice { get; set; }
    }

    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }

    /// <summary>Null until the first product starts the order.</summary>
    [BindProperty(SupportsGet = true)] public int? OrderId { get; set; }

    [BindProperty(SupportsGet = true)] public string? Tab { get; set; }
    [BindProperty(SupportsGet = true)] public string? Search { get; set; }
    [BindProperty(SupportsGet = true)] public int? CategoryId { get; set; }

    /// <summary>How many pages of the products found are shown.</summary>
    [BindProperty(SupportsGet = true)]
    public int Pages { get; set => field = Math.Clamp(value, 1, CallLimits.MaxProductPages); } = 1;

    /// <summary>The product whose quantity popover is open.</summary>
    [BindProperty(SupportsGet = true)] public Guid? ProductId { get; set; }

    /// <summary>Sent with the first product, so that sending it twice starts one order.</summary>
    [BindProperty] public Guid SubmissionId { get; set; }

    [BindProperty] public string? OrderQuantity { get; set; }

    [BindProperty] public List<ReviewedLine> Reviewed { get; set; } = [];

    /// <summary>Shown on the location's page, which reads the same entries.</summary>
    [TempData] public string? StatusMessage { get; set; }

    [TempData] public string? ProblemMessage { get; set; }

    public string? ErrorMessage { get; private set; }
    public DraftOrderDto Order { get; private set; } = null!;
    public RepCategoryDto[] Categories { get; private set; } = [];

    /// <summary>What the order pad lists, or null on the other tabs.</summary>
    public RepProductMatchesDto? Found { get; private set; }

    /// <summary>The open popover, or null when it is closed.</summary>
    public QuantityPopover? Popover { get; private set; }

    public decimal Total => Order.Lines.Sum(line => line.Quantity * (line.Product?.UnitPrice ?? 0m));

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        SubmissionId = Guid.CreateVersion7();
        return ShowAsync(cancellationToken);
    }

    /// <summary>Puts the popover's product on the order, or changes how many of it are ordered.</summary>
    public async Task<IActionResult> OnPostSetAsync(CancellationToken cancellationToken)
    {
        if (ProductId is not { } productId || (OrderId is null && SubmissionId == Guid.Empty))
            return BadRequest();

        if (QuantityPopover.ReadQuantity(OrderQuantity, out string? problem) is not { } quantity)
        {
            ModelState.AddModelError(nameof(OrderQuantity), problem!);
            return await ShowAsync(cancellationToken);
        }

        ApiCallResult<ChangedOrderDto> result = await ReadAccessAsync(OrderId is { } orderId
            ? api.SetOrderLineAsync(LocationId, orderId, productId, quantity, cancellationToken)
            : api.StartOrderAsync(LocationId, SubmissionId, productId, quantity, cancellationToken));
        if (result.Value is { } changed)
            return ShowAgain(changed.Id, productId);

        // Trying again from the same popover sends the same submission id, so it cannot start a second order.
        if (result.StatusCode is null or >= HttpStatusCode.InternalServerError)
        {
            ModelState.AddModelError(
                nameof(OrderQuantity), "Saving did not finish. Try again. The product will be added only once.");
            return await ShowAsync(cancellationToken);
        }

        // The API refuses a valid quantity only when the order can hold no more products.
        if (result.StatusCode == HttpStatusCode.BadRequest)
            ErrorMessage = $"An Order can have up to {CallLimits.MaxOrderLines} products.";
        return await ShowFailureAsync(result.StatusCode, "Nothing was saved.", cancellationToken);
    }

    public async Task<IActionResult> OnPostRemoveAsync(CancellationToken cancellationToken)
    {
        if (ProductId is not { } productId || OrderId is not { } orderId)
            return BadRequest();

        ApiCallResult<ChangedOrderDto> result = await ReadAccessAsync(
            api.RemoveOrderLineAsync(LocationId, orderId, productId, cancellationToken));
        return result.Value is null
            ? await ShowFailureAsync(result.StatusCode, "The product was not removed.", cancellationToken)
            : ShowAgain(orderId, productId);
    }

    /// <summary>Submits the order as the rep reviewed it. Submitting it twice is safe.</summary>
    public async Task<IActionResult> OnPostSubmitAsync(CancellationToken cancellationToken)
    {
        if (OrderId is not { } orderId || Reviewed.Count == 0)
            return BadRequest();
        List<ReviewedLineDto> lines = [];
        foreach (ReviewedLine line in Reviewed)
        {
            if (!decimal.TryParse(
                    line.UnitPrice, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal price))
                return BadRequest();
            lines.Add(new ReviewedLineDto(line.ProductId, line.Quantity, price));
        }

        ApiCallResult<ChangedOrderDto> result = await ReadAccessAsync(
            api.SubmitOrderAsync(LocationId, orderId, lines, cancellationToken));
        if (result.Value is not null)
        {
            StatusMessage = $"Order {orderId} submitted. It is Pending until the next order cut-off.";
            return RedirectToPage("./LocationHub", new { LocationId });
        }

        if (result.StatusCode == HttpStatusCode.PreconditionFailed)
            ErrorMessage = "The Order was not submitted, because it or its prices changed after this page opened. " +
                "Check it as it is now, then submit it.";
        return await ShowFailureAsync(result.StatusCode, "The Order was not submitted.", cancellationToken);
    }

    internal DraftOrderLineDto? FindLine(Guid productId) =>
        Array.Find(Order.Lines, line => line.ProductId == productId);

    /// <summary>The route values that keep the rep where they are, with the popover open for a product or closed.</summary>
    internal Dictionary<string, string> Here(Guid? productId = null, int? pages = null)
    {
        Dictionary<string, string> values = AtTab(Tab ?? PadTab);
        if (!string.IsNullOrWhiteSpace(Search))
            values["search"] = Search;
        if (CategoryId is { } categoryId)
            values["categoryId"] = categoryId.ToString(CultureInfo.InvariantCulture);
        if ((pages ?? Pages) is > 1 and var shown)
            values["pages"] = shown.ToString(CultureInfo.InvariantCulture);
        if (productId is { } id)
            values["productId"] = id.ToString();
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

    // The rep comes back to the product that they changed.
    private RedirectToPageResult ShowAgain(int orderId, Guid productId)
    {
        OrderId = orderId;
        return RedirectToPage(null, null, Here(), $"product-{productId}");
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
        return await ShowAsync(cancellationToken);
    }

    // The location's own page says whose it is now and what state its orders are in.
    private RedirectToPageResult Close(string? whatFailed)
    {
        ProblemMessage = $"{whatFailed} You can no longer change an Order here that was submitted, or that is for a Location assigned to someone else."
            .TrimStart();
        return RedirectToPage("./LocationHub", new { LocationId });
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        if (Search?.Length > CatalogLimits.MaxNameLength)
            return BadRequest();
        if (Tab is not (LowTab or ReviewTab))
            Tab = PadTab;

        ApiCallResult<DraftOrderDto> order = await ReadAccessAsync(
            api.GetDraftOrderAsync(LocationId, OrderId, cancellationToken));
        if (order.StatusCode == HttpStatusCode.Conflict)
            return Close(null);
        if (order.Value is null)
            return StaffAccessFilter.Failure(order.StatusCode);
        Order = order.Value;

        if (Tab == PadTab)
        {
            ApiCallResult<RepCategoryDto[]> categories = await api.GetRepCategoriesAsync(cancellationToken);
            ApiCallResult<RepProductMatchesDto> found = await api.FindRepProductsAsync(
                Search, CategoryId, Pages, cancellationToken);
            if (categories.Value is null || found.Value is null)
                return StaffAccessFilter.Failure(categories.Value is null ? categories.StatusCode : found.StatusCode);
            Categories = categories.Value;
            Found = found.Value;
        }

        if (ProductId is { } productId)
        {
            LowProductDto? low = Array.Find(Order.Low?.Items ?? [], item => item.Product.Id == productId);
            DraftOrderLineDto? line = FindLine(productId);
            RepProductDto? product = line?.Product ?? low?.Product ??
                Array.Find(Found?.Items ?? [], item => item.Id == productId);

            // A product that is not on this tab has no popover, for example after its permission was removed.
            if (product is not null)
                Popover = new QuantityPopover(
                    product,
                    low is null ? null : SuggestedProductDto.DescribeStock(low.Count, isLow: true),
                    HttpMethods.IsPost(Request.Method)
                        ? OrderQuantity
                        : line?.Quantity.ToString(CultureInfo.InvariantCulture));
        }

        return Page();
    }
}

using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using Sales.Web.Services;

namespace Sales.Web.Pages.Customer;

/// <summary>
///     Lets a customer build one order for several branches of their chain and place it as an order for each branch: which
///     branches, then which products, then what every branch gets and costs. A wide screen has the products and branches
///     in a grid, and any other has one product at a time. Each change is stored at once.
/// </summary>
public sealed class BranchesModel(BuyerClient api) : BuyerPageModel(api)
{
    public const string BranchesStep = "branches";
    public const string ProductsStep = "products";
    public const string ReviewStep = "review";

    /// <summary>The choice of all products instead of a Range.</summary>
    public const int AllProducts = 0;

    /// <summary>The Master Location.</summary>
    [BindProperty(SupportsGet = true)] public int ChainId { get; set; }

    [BindProperty(SupportsGet = true)] public string? Step { get; set; }
    [BindProperty(SupportsGet = true)] public string? Search { get; set; }
    [BindProperty(SupportsGet = true)] public int? CategoryId { get; set; }

    /// <summary>The Range that is shown, <see cref="AllProducts" />, or null for the one that the customer starts with.</summary>
    [BindProperty(SupportsGet = true)] public int? RangeId { get; set; }

    /// <summary>The last product on the previous page, as an opaque cursor.</summary>
    [BindProperty(SupportsGet = true)] public string? Cursor { get; set; }

    /// <summary>The product whose quantities are open, instead of the list of products.</summary>
    [BindProperty(SupportsGet = true)] public Guid? ProductId { get; set; }

    /// <summary>Whether the customer is asked to confirm that the order should be deleted.</summary>
    [BindProperty(SupportsGet = true)] public bool Confirm { get; set; }

    /// <summary>The order that was just placed, which the page then confirms.</summary>
    [BindProperty(SupportsGet = true)] public int? PlacedId { get; set; }

    /// <summary>The branches that are ticked.</summary>
    [BindProperty] public int[] BranchIds { get; set; } = [];

    /// <summary>The quantity for every branch that has no own one, as it was typed.</summary>
    [BindProperty] public string? AllQuantity { get; set; }

    /// <summary>The unit that the page asked for the quantities in.</summary>
    [BindProperty] public string? OrderUnit { get; set; }

    [BindProperty] public List<BranchEntry> Entries { get; set; } = [];

    /// <summary>What a branch that should come off gets instead, by product, as it was typed.</summary>
    [BindProperty(Name = nameof(Own))] public Dictionary<Guid, string?> Own { get; set; } = [];

    /// <summary>What went wrong with what was just sent, when the same page is shown again.</summary>
    public string? Problem { get; private set; }

    public BuyerBranchOrder Order { get; private set; } = null!;
    public BuyerBranchProducts? Products { get; private set; }

    /// <summary>The product whose quantities are open, or null when none is.</summary>
    public RepProductDto? Product { get; private set; }

    /// <summary>What every branch would order. Null while something on the order needs attention first.</summary>
    public SplitReview? Review { get; private set; }

    public PlacedSplit? Placed { get; private set; }

    /// <summary>The branch that can't come off yet, because it still gets products.</summary>
    public ChainBranchDto? Correcting { get; private set; }

    internal bool IsNarrowed => !string.IsNullOrWhiteSpace(Search) || CategoryId is not null;

    private BranchQuantityForm Typed => new(AllQuantity, Entries);

    /// <summary>The open product with what was typed, or with what is on the order.</summary>
    internal BranchQuantityView QuantityView => new(
        Order,
        Product!,
        HttpMethods.IsPost(Request.Method) ? Typed : BranchQuantityForm.Of(Order.Find(Product!.Id), Product),
        Url.Page(null, "Set", Here(Product!.Id))!,
        $"{Url.Page(null, Here())}#product-{Product.Id}");

    /// <summary>The products under each heading, without those that are on the order already.</summary>
    internal BranchGridSection[] Sections
    {
        get
        {
            string? firstUrl = Cursor is not null ? Url.Page(null, HereAt(null)) : null;
            List<BranchGridSection> sections = [];
            if (Products is { InRange: { } inRange, Shown: { } shown })
                sections.Add(Describe(shown.Name, inRange, "range"));
            if (Products?.Others is { } others)
                sections.Add(Describe(sections.Count > 0 ? "Other products" : "All products", others, "other"));
            return [.. sections];

            BranchGridSection Describe(string name, BuyerProductList list, string idPrefix) => new(
                name,
                Array.Exists(list.Items, product => Order.Find(product.Id) is null) ? null
                    : list.Items.Length > 0 ? "All on your order already"
                    : IsNarrowed ? "None match" : "None can be ordered now",
                list.Items,
                idPrefix,
                firstUrl,
                list.Next is { } next ? Url.Page(null, HereAt(next)) : null);
        }
    }

    internal BranchGridView Grid => new(
        Order,
        Sections,
        Url.Page(null, "Row", new { ChainId })!,
        productId => Url.Page(null, Here(productId))!,
        IsNarrowed ? "No products match. Try another category or search." : "There are no products here.");

    public Task<IActionResult> OnGetAsync() => ShowAsync();

    /// <summary>Starts the order for the ticked branches, or changes which branches it is for.</summary>
    public async Task<IActionResult> OnPostBranchesAsync()
    {
        Step = BranchesStep;
        if (BranchIds.Length == 0)
        {
            Problem = "Choose at least one branch.";
            return await ShowAsync();
        }

        BuyerReply<ChangedBranchOrder> reply = await PostAsync("order/branches", new { branchIds = BranchIds });
        if (reply.Value is not null)
            return RedirectToPage(null, null, AtStep(ProductsStep));
        if (reply.Status != HttpStatusCode.UnprocessableEntity)
            return await ShowFailureAsync(reply.Status, "The branches were not saved.");

        // Taking a branch off would lose what was entered for it, so the customer sees that first.
        return await ShowAsync(isCorrecting: true);
    }

    /// <summary>Changes what a branch gets that should come off, and then tries to take it off again.</summary>
    public async Task<IActionResult> OnPostCorrectAsync(int branchId, bool allZero)
    {
        Step = BranchesStep;
        IActionResult page = await ShowAsync(isCorrecting: true);
        if (page is not PageResult)
            return page;

        // Somebody else, or another page, has taken it off or emptied it already.
        if (Correcting?.Id != branchId)
            return await OnPostBranchesAsync();

        List<object> lines = [];
        foreach ((MultiBranchLineDto line, decimal quantity) in Order.SplitFor(branchId))
        {
            decimal? wanted = allZero ? 0m : Units.Read(Own.GetValueOrDefault(line.ProductId));
            if (wanted is null || (wanted != quantity && wanted != 0m))
            {
                string? problem = line.Product is not { IsOrderable: true } || line.NeedsNewQuantity
                    ? "Enter 0, because this can't be ordered as it is now"
                    : BranchQuantityForm.FindProblem(line.Product.Measure, wanted);
                if (problem is not null)
                    ModelState.AddModelError(OwnKey(line.ProductId), problem);
            }

            lines.Add(new { productId = line.ProductId, quantity = wanted ?? 0m });
        }

        if (!ModelState.IsValid)
            return page;
        BuyerReply<ChangedBranchOrder> reply = await PostAsync($"order/branches/{branchId}/quantities", new { lines });
        if (reply.Value is null)
            return await ShowFailureAsync(reply.Status, "Nothing was changed.");
        Own.Clear();
        ModelState.Clear();
        return await OnPostBranchesAsync();
    }

    /// <summary>Puts the open product on the order, or replaces its quantities.</summary>
    public async Task<IActionResult> OnPostSetAsync()
    {
        if (ProductId is not { } productId)
            return BadRequest();

        Step = ProductsStep;
        if (Typed.Read() is not var (forAll, adjustments))
            return await ShowQuantityProblemsAsync() ?? Page();

        BuyerReply<ChangedBranchOrder> reply = await SetLineAsync(productId, forAll, adjustments);
        if (reply.Value is not null)
        {
            StatusMessage = "Your order was updated.";
            return RedirectToPage(null, null, Here(), $"product-{productId}");
        }

        // Quantities that fit are refused only when the order is full, or when how the product is sold has just changed.
        if (reply.Status == HttpStatusCode.BadRequest)
        {
            if (await ShowQuantityProblemsAsync() is { } page)
                return page;
            Problem = RefusedLine;
        }

        return await ShowFailureAsync(reply.Status, "Nothing was changed.");
    }

    /// <summary>
    ///     Saves one row of the grid, whose script sends it. A row without quantities takes its product off the order. The
    ///     answer is JSON: whether the product is on the order now, or what stopped it from being saved.
    /// </summary>
    public async Task<IActionResult> OnPostRowAsync()
    {
        if (ProductId is not { } productId)
            return BadRequest();

        Step = ProductsStep;
        if (Typed.Read() is not var (forAll, adjustments))
            return await RefuseRowAsync();

        bool isOnOrder = forAll > 0m || adjustments.Exists(adjustment => adjustment.Quantity > 0m);
        BuyerReply<ChangedBranchOrder> reply = isOnOrder
            ? await SetLineAsync(productId, forAll, adjustments)
            : await PostAsync($"order/lines/{productId}/removal", new { });
        if (reply.Value is not null)
            return new JsonResult(new { isOnOrder });

        return reply.Status switch
        {
            HttpStatusCode.BadRequest => await RefuseRowAsync(),
            HttpStatusCode.UnprocessableEntity => RowProblem(reply.Status, "Not saved, because this can't be ordered now."),
            HttpStatusCode.Unauthorized => RowProblem(reply.Status, "Not saved, because you were signed out. Reload this page."),
            HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed => RowProblem(
                reply.Status, "Not saved, because the order or its branches changed after you opened the page. Reload this page."),
            _ => RowProblem(HttpStatusCode.ServiceUnavailable, "Not saved. Try again.", canRetry: true)
        };
    }

    /// <summary>Takes a product off the order for every branch.</summary>
    public async Task<IActionResult> OnPostRemoveAsync()
    {
        if (ProductId is not { } productId)
            return BadRequest();

        BuyerReply<ChangedBranchOrder> reply = await PostAsync($"order/lines/{productId}/removal", new { });
        if (reply.Value is null)
            return await ShowFailureAsync(reply.Status, "The product was not removed.");
        StatusMessage = "The product was removed from your order.";
        return RedirectToPage(null, null, Here());
    }

    /// <summary>Remembers the Range that is shown as the one to start with, or forgets it.</summary>
    public async Task<IActionResult> OnPostStartRangeAsync(int? startRangeId)
    {
        BuyerReply<ChangedBranchOrder> reply = await PostAsync("start-range", new { rangeId = startRangeId });
        if (reply.Value is null)
            return await ShowFailureAsync(reply.Status, "Your choice was not saved.");
        StatusMessage = startRangeId is null ? "You start with the first range again." : "You start with this range from now on.";
        return RedirectToPage(null, null, Here());
    }

    /// <summary>Deletes the order. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostDeleteAsync()
    {
        BuyerReply<ChangedBranchOrder> reply = await PostAsync("order/removal", new { });
        if (reply.Value is null)
            return await ShowFailureAsync(reply.Status, "Your order was not deleted.");
        StatusMessage = "Your order for multiple branches was deleted.";
        return RedirectToPage(null, null, AtStep(BranchesStep));
    }

    /// <summary>Places an order for each branch, as the customer reviewed them. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostPlaceAsync(int orderId, string? seen)
    {
        Step = ReviewStep;
        BuyerReply<ChangedBranchOrder> reply = await PostAsync($"order/{orderId}/placement", new { seen });
        if (reply.Value is not null)
            return RedirectToPage(null, null, new { ChainId, placedId = orderId });
        Problem = reply.Status switch
        {
            HttpStatusCode.PreconditionFailed =>
                "Your orders were not placed, because the order, a price or an offer changed after you opened the page. Check it as it is now, then try again.",
            HttpStatusCode.UnprocessableEntity => "Your orders were not placed, because a product can't be ordered as it is.",
            _ => null
        };
        return Problem is null ? await ShowFailureAsync(reply.Status, "Your orders were not placed.") : await ShowAsync();
    }

    /// <summary>What the box of a product shows for the branch that should come off.</summary>
    internal string? OwnFor(Guid productId, decimal quantity) =>
        Own.TryGetValue(productId, out string? typed) ? typed : Units.Format(quantity);

    /// <summary>What the message about that box is stored under.</summary>
    internal static string OwnKey(Guid productId) => $"own-{productId}";

    /// <summary>The route values that keep the customer where they are, with a product open or closed.</summary>
    internal Dictionary<string, string> Here(Guid? productId = null) => HereAt(Cursor, productId);

    /// <summary>The route values for a specific page cursor on the current search.</summary>
    internal Dictionary<string, string> HereAt(string? cursor, Guid? productId = null)
    {
        Dictionary<string, string> values = AtStep(Step ?? ProductsStep);
        if (!string.IsNullOrWhiteSpace(Search))
            values["search"] = Search;
        if (CategoryId is { } categoryId)
            values["categoryId"] = categoryId.ToString(CultureInfo.InvariantCulture);
        if (RangeId is { } rangeId)
            values["rangeId"] = rangeId.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(cursor))
            values["cursor"] = cursor;
        if (productId is { } id)
            values["productId"] = id.ToString();
        return values;
    }

    internal Dictionary<string, string> AtStep(string step) => new()
    {
        ["chainId"] = ChainId.ToString(CultureInfo.InvariantCulture), ["step"] = step
    };

    // Why quantities were refused that the product can have.
    private string RefusedLine => Order.Lines.Length >= CallLimits.MaxOrderLines
        ? $"Nothing was changed. An order can have up to {CallLimits.MaxOrderLines} products."
        : "Nothing was changed, because how the product is sold changed after you opened the page. Check it now, then try again.";

    private Task<BuyerReply<ChangedBranchOrder>> PostAsync(string path, object body) =>
        Api.CallAsync<ChangedBranchOrder>(HttpContext, $"chains/{ChainId}/{path}", body);

    private Task<BuyerReply<ChangedBranchOrder>> SetLineAsync(
        Guid productId, decimal forAll, List<BranchQuantityDto> adjustments) =>
        PostAsync($"order/lines/{productId}", new { quantity = forAll, unit = OrderUnit ?? Units.Each, adjustments });

    private static JsonResult RowProblem(HttpStatusCode status, string problem, bool canRetry = false) =>
        new(new { problem, canRetry }) { StatusCode = (int)status };

    /// <summary>Says what is wrong with the quantities of a row, and in which column.</summary>
    private async Task<JsonResult> RefuseRowAsync()
    {
        IActionResult? page = await ShowQuantityProblemsAsync();
        if (page is not (null or PageResult))
            return RowProblem(HttpStatusCode.ServiceUnavailable, "Not saved. Reload this page.");
        return RowProblem(HttpStatusCode.BadRequest, page is not null
            ? BranchQuantityProblems.DescribeProblems(ModelState, Order.ChosenBranches)
            : Product is null ? "Not saved, because this can't be ordered now." : RefusedLine);
    }

    /// <summary>
    ///     Shows the open product again with what is wrong with its quantities. Returns null when nothing is, or when it is
    ///     no longer open.
    /// </summary>
    private async Task<IActionResult?> ShowQuantityProblemsAsync()
    {
        IActionResult page = await ShowAsync();
        if (page is not PageResult)
            return page;
        return Product is { Measure: var measure } && Typed.AddProblems(ModelState, measure, Order.ChosenIds) ? page : null;
    }

    private async Task<IActionResult> ShowFailureAsync(HttpStatusCode status, string outcome)
    {
        switch (status)
        {
            case HttpStatusCode.Unauthorized:
                return RedirectToPage("./SignIn");
            case HttpStatusCode.NotFound:
                return NotFound();
            case HttpStatusCode.Conflict:
                ErrorMessage = $"{outcome} The order was placed or deleted after you opened the page.";
                return RedirectToPage(null, null, AtStep(BranchesStep));
            case HttpStatusCode.PreconditionFailed:
                Problem = $"{outcome} One of the branches can't be ordered for any more. Check the branches now.";
                Step = BranchesStep;
                break;
            case HttpStatusCode.UnprocessableEntity:
                Problem ??= $"{outcome} A product can't be ordered now.";
                break;
            default:
                Problem ??= $"{outcome} Please try again.";
                break;
        }

        // After a failure on the way, what was typed stays.
        if (status < HttpStatusCode.InternalServerError)
            ProductId = null;
        return await ShowAsync();
    }

    private async Task<IActionResult> ShowAsync(bool isCorrecting = false)
    {
        if (Search?.Length > CatalogLimits.MaxNameLength)
            return BadRequest();

        var orderTask = Api.CallAsync<BuyerBranchOrder>(HttpContext, $"chains/{ChainId}/order");
        Task<PlacedSplit?>? placed = null;
        Task<SplitReview?>? review = null;
        Task<RepProductDto?>? product = null;
        Task<BuyerBranchProducts?>? catalogue = null;
        if (PlacedId is { } placedId)
            placed = Api.SendAsync<PlacedSplit>(HttpContext, $"chains/{ChainId}/order/{placedId}/placement");
        else if (Step == ReviewStep)
            review = Api.SendAsync<SplitReview>(HttpContext, $"chains/{ChainId}/order/review");
        else if (Step != BranchesStep && ProductId is { } productId)
            product = FindOpenProductAsync(productId);
        else if (Step != BranchesStep)
            catalogue = ReadCatalogueAsync();

        // Wait for the requested step, but only observe its result if the order permits that step.
        Task?[] reads = [orderTask, placed, review, product, catalogue];
        await Task.WhenAll(reads.OfType<Task>()).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        HttpContext.RequestAborted.ThrowIfCancellationRequested();
        BuyerReply<BuyerBranchOrder> order = await orderTask;
        if (order.Value is null)
            return order.Status == HttpStatusCode.Unauthorized ? RedirectToPage("./SignIn") : NotFound();
        Order = order.Value;
        if (placed is not null)
        {
            Placed = await placed;
            return Placed is null ? NotFound() : Page();
        }

        // Products need branches to go to.
        if (Order.ChosenIds.Length == 0 || Step == BranchesStep)
        {
            Step = BranchesStep;
            if (HttpMethods.IsGet(Request.Method))
                BranchIds = Order.IsStarted ? Order.ChosenIds : [.. Order.Branches.Select(branch => branch.Id)];
            if (isCorrecting)
                Correcting = Array.Find(Order.ChosenBranches, branch =>
                    !BranchIds.Contains(branch.Id) && Order.SplitFor(branch.Id).Length > 0);
            return Page();
        }

        if (review is not null)
        {
            if (Order.SplitCount > 0 && Array.TrueForAll(Order.Lines, line => line.Problem is null))
                Review = await review;
            return Page();
        }

        Step = ProductsStep;
        if (product is not null)
        {
            Product = await product;
            if (Product is not null)
                return Page();
        }

        Products = await (catalogue ?? ReadCatalogueAsync());
        return Products is null ? NotFound() : Page();
    }

    private Task<BuyerBranchProducts?> ReadCatalogueAsync() =>
        Api.SendAsync<BuyerBranchProducts>(HttpContext, QueryHelpers.AddQueryString(
            $"chains/{ChainId}/products", new Dictionary<string, string?>
            {
                ["search"] = Search,
                ["categoryId"] = CategoryId?.ToString(CultureInfo.InvariantCulture),
                ["rangeId"] = RangeId?.ToString(CultureInfo.InvariantCulture),
                ["cursor"] = Cursor
            }));

    private async Task<RepProductDto?> FindOpenProductAsync(Guid productId)
    {
        RepProductDto? product =
            await Api.SendAsync<RepProductDto>(HttpContext, $"chains/{ChainId}/products/{productId}");
        return product is { IsOrderable: true } ? product : null;
    }
}

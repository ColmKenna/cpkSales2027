using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>
///     Builds one order for several branches of a chain: which branches, then which products with a quantity for all of
///     them that can be adjusted for each, then how it splits, which is saved as a Draft Order for each branch. A wide screen has the products and branches in a grid, and
///     any other has one product at a time. Each change is stored at once. The address says which step, search and product
///     are open.
/// </summary>
public sealed class MultiBranchOrderModel(RepClient api) : StaffDataPageModel
{
    public const string BranchesStep = "branches";
    public const string ProductsStep = "products";
    public const string ReviewStep = "review";

    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Step { get; set; }
    [BindProperty(SupportsGet = true)] public string? Search { get; set; }
    [BindProperty(SupportsGet = true)] public int? CategoryId { get; set; }

    /// <summary>The Range that the list of products is narrowed to.</summary>
    [BindProperty(SupportsGet = true)] public int? RangeId { get; set; }

    /// <summary>The last product on the previous page, as an opaque cursor.</summary>
    [BindProperty(SupportsGet = true)] public string? Cursor { get; set; }

    /// <summary>The product whose quantities are open, instead of the list of products.</summary>
    [BindProperty(SupportsGet = true)] public Guid? ProductId { get; set; }

    /// <summary>Whether the rep is asked to confirm that the order should be deleted.</summary>
    [BindProperty(SupportsGet = true)] public bool Confirm { get; set; }

    /// <summary>The branches that are ticked, or those that the reviewed split was for.</summary>
    [BindProperty] public int[] BranchIds { get; set; } = [];

    /// <summary>The quantity for every branch that is not adjusted, as the rep typed it.</summary>
    [BindProperty] public string? AllQuantity { get; set; }

    /// <summary>The unit that the page asked for the quantities in.</summary>
    [BindProperty] public string? OrderUnit { get; set; }

    [BindProperty] public List<BranchEntry> Entries { get; set; } = [];

    /// <summary>The order that the rep reviewed the split of, and how it was then.</summary>
    [BindProperty] public int ReviewedId { get; set; }

    [BindProperty] public int ReviewedRevision { get; set; }

    /// <summary>Shown on the location's page, when there is nothing to build here any more.</summary>
    [TempData] public string? ProblemMessage { get; set; }

    public string? ErrorMessage { get; private set; }
    public MultiBranchOrderDto Order { get; private set; } = null!;
    public RepCategoryDto[] Categories { get; private set; } = [];
    public RepRangeDto[] Ranges { get; private set; } = [];

    /// <summary>What the list of products has, or null when it is not shown.</summary>
    public RepProductMatchesDto? Found { get; private set; }

    /// <summary>The product whose quantities are open, or null when none is.</summary>
    public RepProductDto? Product { get; private set; }

    /// <summary>What the rep typed for the open product.</summary>
    private BranchQuantityForm Typed => new(AllQuantity, Entries);

    /// <summary>The open product with what the rep typed, or with what is on the order.</summary>
    internal BranchQuantityView QuantityView => new(
        Order,
        Product!,
        HttpMethods.IsPost(Request.Method) ? Typed : BranchQuantityForm.Of(FindLine(Product!.Id), Product),
        Url.Page(null, "Set", Here(Product!.Id))!,
        $"{Url.Page(null, Here())}#product-{Product.Id}");

    internal bool IsNarrowed => !string.IsNullOrWhiteSpace(Search) || CategoryId is not null || RangeId is not null;

    /// <summary>The Agreed Ranges to list above the other products, without those that a search leaves empty.</summary>
    internal AgreedProductsDto[] AgreedSections =>
        [.. (Found?.Agreed ?? []).Where(range => !IsNarrowed || range.Items.Length > 0)];

    /// <summary>The same products as the list, for wide screens. Null when the list is not shown.</summary>
    internal BranchGridView? Grid
    {
        get
        {
            if (Found is null)
                return null;
            string? firstUrl = Cursor is not null ? Url.Page(null, HereAt(null)) : null;
            RepProductDto[] others = NotOnOrder(Found.Items);
            return new BranchGridView(
                Order,
                [
                    .. AgreedSections.Select(range => new BranchGridSection(
                        range.Name,
                        NotOnOrder(range.Items).Length == 0
                            ? "Agreed Range. Its products are listed above or can't be ordered now."
                            : "Agreed Range",
                        range.Items,
                        $"grid-agreed-{range.RangeId}",
                        firstUrl,
                        range.Next is { } next ? Url.Page(null, HereAt(next)) : null)),
                    new BranchGridSection(
                        AgreedSections.Length > 0 || Order.Lines.Length > 0 ? "Other products" : "Products",
                        others.Length > 0 ? null
                            : Found.Items.Length > 0 ? "All listed above"
                            : IsNarrowed ? "None match" : "None",
                        Found.Items,
                        "grid-found",
                        firstUrl,
                        Found.Next is { } nextFound ? Url.Page(null, HereAt(nextFound)) : null)
                ],
                Url.Page(null, "Row", new { LocationId })!,
                productId => Url.Page(null, Here(productId))!,
                string.IsNullOrWhiteSpace(Search) ? "There are no products here" : $"No products match '{Search}'");

            RepProductDto[] NotOnOrder(RepProductDto[] products) =>
                [.. products.Where(product => FindLine(product.Id) is null)];
        }
    }

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowAsync(cancellationToken);

    /// <summary>Starts the order for the ticked branches, or changes which branches it is for.</summary>
    public async Task<IActionResult> OnPostBranchesAsync(CancellationToken cancellationToken)
    {
        Step = BranchesStep;
        if (BranchIds.Length == 0)
        {
            ErrorMessage = "Choose at least one branch.";
            return await ShowAsync(cancellationToken);
        }

        ApiCallResult<ChangedMultiBranchOrderDto> result = await ReadAccessAsync(
            api.SetOrderBranchesAsync(LocationId, BranchIds, cancellationToken));
        return result.Value is null
            ? await ShowFailureAsync(result.StatusCode, "The branches were not saved.", cancellationToken)
            : RedirectToPage(null, null, AtStep(ProductsStep));
    }

    /// <summary>Puts the open product on the order, or replaces its quantities.</summary>
    public async Task<IActionResult> OnPostSetAsync(CancellationToken cancellationToken)
    {
        if (ProductId is not { } productId)
            return BadRequest();

        Step = ProductsStep;
        if (Typed.Read() is not var (forAll, adjustments))
            return await ShowQuantityProblemsAsync(cancellationToken) ?? Page();

        ApiCallResult<ChangedMultiBranchOrderDto> result =
            await SetLineAsync(productId, forAll, adjustments, cancellationToken);
        if (result.Value is not null)
            return RedirectToPage(null, null, Here(), $"product-{productId}");

        // The API refuses quantities that the product can have only when the order can hold no more products, or when
        // how it is sold changed after the page opened.
        if (result.StatusCode == HttpStatusCode.BadRequest)
        {
            if (await ShowQuantityProblemsAsync(cancellationToken) is { } page)
                return page;
            ErrorMessage = DescribeRefusedLine();
        }

        if (result.StatusCode == HttpStatusCode.UnprocessableEntity)
            ErrorMessage = NotOrderable;
        return await ShowFailureAsync(result.StatusCode, "Nothing was saved.", cancellationToken);
    }

    /// <summary>
    ///     Saves one row of the grid, whose script sends it. A row without quantities takes its product off the order. The
    ///     answer is JSON: whether the product is on the order now, or what stopped it from being saved.
    /// </summary>
    public async Task<IActionResult> OnPostRowAsync(CancellationToken cancellationToken)
    {
        if (ProductId is not { } productId)
            return BadRequest();

        Step = ProductsStep;
        if (Typed.Read() is not var (forAll, adjustments))
            return await RefuseRowAsync(cancellationToken);

        bool isOnOrder = forAll > 0m || adjustments.Exists(adjustment => adjustment.Quantity > 0m);
        ApiCallResult<ChangedMultiBranchOrderDto> result = isOnOrder
            ? await SetLineAsync(productId, forAll, adjustments, cancellationToken)
            : await ReadAccessAsync(api.RemoveMultiBranchLineAsync(LocationId, productId, cancellationToken));
        if (result.Value is not null)
            return new JsonResult(new { isOnOrder });

        return result.StatusCode switch
        {
            HttpStatusCode.BadRequest => await RefuseRowAsync(cancellationToken),
            HttpStatusCode.UnprocessableEntity => RowProblem(result.StatusCode, NotOrderable),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound => RowProblem(
                result.StatusCode, "Not saved, because you can't order here now. Reload this page."),
            HttpStatusCode.Conflict => RowProblem(result.StatusCode, $"Nothing was saved. {OrderIsGone}"),
            HttpStatusCode.PreconditionFailed => RowProblem(
                result.StatusCode, $"Nothing was saved. {BranchesChanged} Reload this page."),
            _ => RowProblem(HttpStatusCode.ServiceUnavailable, "Nothing was saved. Try again.", canRetry: true)
        };
    }

    /// <summary>Takes a product off the order for every branch.</summary>
    public async Task<IActionResult> OnPostRemoveAsync(CancellationToken cancellationToken)
    {
        if (ProductId is not { } productId)
            return BadRequest();

        ApiCallResult<ChangedMultiBranchOrderDto> result = await ReadAccessAsync(
            api.RemoveMultiBranchLineAsync(LocationId, productId, cancellationToken));
        return result.Value is null
            ? await ShowFailureAsync(result.StatusCode, "The product was not removed.", cancellationToken)
            : RedirectToPage(null, null, Here(), $"product-{productId}");
    }

    /// <summary>Saves the split as the rep reviewed it, as a Draft Order for each branch. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostSplitAsync(CancellationToken cancellationToken)
    {
        Step = ReviewStep;
        ApiCallResult<SavedSplitDto> result = await ReadAccessAsync(api.SplitMultiBranchOrderAsync(
            LocationId, ReviewedId, ReviewedRevision, BranchIds, cancellationToken));
        if (result.Value is { Orders: var orders })
        {
            StatusMessage = orders == 1
                ? "1 Draft Order created. Submit it when it is ready."
                : $"{orders} Draft Orders created, one for each branch that gets something. Submit each one when it is ready.";
            return RedirectToPage("./LocationHub", new { LocationId });
        }

        ErrorMessage = result.StatusCode switch
        {
            HttpStatusCode.PreconditionFailed =>
                "Nothing was saved, because the multi-branch order changed after this page opened. Check the split now, then save it.",
            HttpStatusCode.UnprocessableEntity =>
                "Nothing was saved, because something on the multi-branch order can't be ordered as it is.",
            _ => null
        };
        return ErrorMessage is null
            ? await ShowFailureAsync(result.StatusCode, "The Draft Orders were not created.", cancellationToken)
            : await ShowAsync(cancellationToken);
    }

    /// <summary>Deletes the order. Sending it twice is safe.</summary>
    public async Task<IActionResult> OnPostDeleteAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<ChangedMultiBranchOrderDto> result = await ReadAccessAsync(
            api.DeleteMultiBranchOrderAsync(LocationId, cancellationToken));
        if (result.Value is null)
            return await ShowFailureAsync(result.StatusCode, "The multi-branch order was not deleted.", cancellationToken);

        StatusMessage = "Multi-branch order deleted.";
        return RedirectToPage("./LocationHub", new { LocationId });
    }

    /// <summary>The line of a product, or null when it is not on the order.</summary>
    internal MultiBranchLineDto? FindLine(Guid productId) => Order.Find(productId);

    /// <summary>The route values that keep the rep where they are, with a product open or closed.</summary>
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
        ["locationId"] = LocationId.ToString(CultureInfo.InvariantCulture), ["step"] = step
    };

    private const string NotOrderable = "Nothing was saved, because this product can't be ordered any more.";

    private const string OrderIsGone =
        "The multi-branch order was deleted after the page opened, or this Location was closed for good.";

    private const string BranchesChanged =
        "One of the branches was closed for good, left the chain or was taken off after this page opened.";

    private Task<ApiCallResult<ChangedMultiBranchOrderDto>> SetLineAsync(
        Guid productId, decimal forAll, List<BranchQuantityDto> adjustments, CancellationToken cancellationToken) =>
        ReadAccessAsync(api.SetMultiBranchLineAsync(
            LocationId, new OrderEntryDto(productId, forAll, OrderUnit ?? Units.Each), adjustments, cancellationToken));

    // Why the API refused quantities that the product can have.
    private string DescribeRefusedLine() =>
        Order.Lines.Length >= CallLimits.MaxOrderLines
            ? $"An Order can have up to {CallLimits.MaxOrderLines} products."
            : "Nothing was saved, because how the product is sold changed after this page opened. Check it now, then try again.";

    private static JsonResult RowProblem(HttpStatusCode? status, string problem, bool canRetry = false) =>
        new(new { problem, canRetry }) { StatusCode = (int?)status };

    /// <summary>Says what is wrong with the quantities of a row, and in which column.</summary>
    private async Task<JsonResult> RefuseRowAsync(CancellationToken cancellationToken)
    {
        IActionResult? page = await ShowQuantityProblemsAsync(cancellationToken);
        if (page is not (null or PageResult))
            return RowProblem(HttpStatusCode.ServiceUnavailable, "Nothing was saved. Try again.", canRetry: true);
        if (page is null)
            return RowProblem(HttpStatusCode.BadRequest, Product is null ? NotOrderable : DescribeRefusedLine());

        return RowProblem(HttpStatusCode.BadRequest, BranchQuantityProblems.DescribeProblems(ModelState, Order.ChosenBranches));
    }

    /// <summary>
    ///     Shows the open product again with what is wrong with its quantities. Returns null when nothing is, or when it is
    ///     no longer open.
    /// </summary>
    private async Task<IActionResult?> ShowQuantityProblemsAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await ShowAsync(cancellationToken);
        if (page is not PageResult)
            return page;
        return Product is { Measure: var measure } && Typed.AddProblems(ModelState, measure, Order.ChosenIds) ? page : null;
    }

    private async Task<IActionResult> ShowFailureAsync(
        HttpStatusCode? status, string whatFailed, CancellationToken cancellationToken)
    {
        switch (status)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound:
                return StaffAccessFilter.Failure(status);
            case HttpStatusCode.Conflict:
                return Leave($"{whatFailed} {OrderIsGone}");
        }

        ErrorMessage ??= status == HttpStatusCode.PreconditionFailed
            ? $"{whatFailed} {BranchesChanged} Check the branches now."
            : $"{whatFailed} Try again. Doing it twice is safe.";
        if (status == HttpStatusCode.PreconditionFailed)
            Step = BranchesStep;

        // After a failure on the way, what the rep typed stays.
        if (status is not null and < HttpStatusCode.InternalServerError)
            ProductId = null;
        return await ShowAsync(cancellationToken);
    }

    private RedirectToPageResult Leave(string problem)
    {
        ProblemMessage = problem;
        TempData.Keep(nameof(StatusMessage));
        return RedirectToPage("./LocationHub", new { LocationId });
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        if (Search?.Length > CatalogLimits.MaxNameLength)
            return BadRequest();

        var orderTask = api.GetMultiBranchOrderAsync(LocationId, cancellationToken);
        Task<ApiCallResult<RepProductDto[]>>? productTask = null;
        CatalogueReads? catalogue = null;
        if (Step is not (BranchesStep or ReviewStep))
        {
            if (ProductId is { } productId)
            {
                productTask = api.GetRepProductsAsync(LocationId, [productId], cancellationToken);
                await Task.WhenAll(orderTask, productTask);
            }
            else
            {
                catalogue = StartCatalogueReads(cancellationToken);
                await Task.WhenAll(orderTask, catalogue.Categories, catalogue.Ranges, catalogue.Found);
            }
        }

        ApiCallResult<MultiBranchOrderDto> order = RecordAccess(await orderTask);
        if (order.StatusCode == HttpStatusCode.Conflict)
            return Leave("You can't order for the branches here, because this Location is closed for good.");
        if (order.Value is null)
            return StaffAccessFilter.Failure(order.StatusCode);
        Order = order.Value;

        // Products need branches to go to.
        if (Order.ChosenIds.Length == 0 || Step == BranchesStep)
        {
            Step = BranchesStep;
            if (HttpMethods.IsGet(Request.Method))
                BranchIds = Order.IsStarted ? Order.ChosenIds : [.. Order.Branches.Select(branch => branch.Id)];
            return Page();
        }
        if (Step == ReviewStep)
            return Page();

        Step = ProductsStep;
        if (productTask is not null)
        {
            ApiCallResult<RepProductDto[]> products = await productTask;
            if (products.Value is null)
                return StaffAccessFilter.Failure(products.StatusCode);
            Product = products.Value.SingleOrDefault(product => product.IsOrderable);
            if (Product is not null)
                return Page();
        }

        // A missing or unavailable product returns the rep to the list.
        if (catalogue is null)
        {
            catalogue = StartCatalogueReads(cancellationToken);
            await Task.WhenAll(catalogue.Categories, catalogue.Ranges, catalogue.Found);
        }

        ApiCallResult<RepCategoryDto[]> categories = await catalogue.Categories;
        ApiCallResult<RepRangeDto[]> ranges = await catalogue.Ranges;
        ApiCallResult<RepProductMatchesDto> found = await catalogue.Found;
        if (categories.Value is null)
            return StaffAccessFilter.Failure(categories.StatusCode);
        if (ranges.Value is null)
            return StaffAccessFilter.Failure(ranges.StatusCode);
        if (found.Value is null)
            return StaffAccessFilter.Failure(found.StatusCode);
        (Categories, Ranges, Found) = (categories.Value, ranges.Value, found.Value);
        return Page();
    }

    private sealed record CatalogueReads(
        Task<ApiCallResult<RepCategoryDto[]>> Categories,
        Task<ApiCallResult<RepRangeDto[]>> Ranges,
        Task<ApiCallResult<RepProductMatchesDto>> Found);

    private CatalogueReads StartCatalogueReads(CancellationToken cancellationToken) => new(
        api.GetRepCategoriesAsync(cancellationToken),
        api.GetRepRangesAsync(cancellationToken),
        api.FindRepProductsAsync(LocationId, Search, CategoryId, RangeId, Cursor, cancellationToken,
            excludeUnavailable: string.IsNullOrWhiteSpace(Search), separateAgreed: true));
}

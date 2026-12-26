using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>
///     Builds one order for several branches of a chain: which branches, then one product at a time with a quantity for
///     all of them that can be adjusted for each, then how it splits. Each change is stored at once. The address says which
///     step, search and product are open.
/// </summary>
public sealed class MultiBranchOrderModel(RepClient api) : StaffDataPageModel
{
    public const string BranchesStep = "branches";
    public const string ProductsStep = "products";
    public const string ReviewStep = "review";

    /// <summary>What the rep typed for one branch. Empty is what every branch gets.</summary>
    public sealed class BranchEntry
    {
        public int BranchId { get; set; }
        public string? Quantity { get; set; }
    }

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

    /// <summary>The branches that are ticked.</summary>
    [BindProperty] public int[] BranchIds { get; set; } = [];

    /// <summary>The quantity for every branch that is not adjusted, as the rep typed it.</summary>
    [BindProperty] public string? AllQuantity { get; set; }

    /// <summary>The unit that the page asked for the quantities in.</summary>
    [BindProperty] public string? OrderUnit { get; set; }

    [BindProperty] public List<BranchEntry> Entries { get; set; } = [];

    /// <summary>Shown on the location's page, which reads the same entry.</summary>
    [TempData] public string? StatusMessage { get; set; }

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

    internal bool IsNarrowed => !string.IsNullOrWhiteSpace(Search) || CategoryId is not null || RangeId is not null;

    /// <summary>The Agreed Ranges to list above the other products, without those that a search leaves empty.</summary>
    internal AgreedProductsDto[] AgreedSections =>
        [.. (Found?.Agreed ?? []).Where(range => !IsNarrowed || range.Items.Length > 0)];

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
        decimal? forAll = ReadQuantity(AllQuantity, 0m);
        List<BranchQuantityDto> adjustments = [];
        bool isReadable = forAll is not null;
        foreach (BranchEntry entry in Entries.Where(entry => !string.IsNullOrWhiteSpace(entry.Quantity)))
        {
            if (Units.Read(entry.Quantity) is { } quantity)
                adjustments.Add(new BranchQuantityDto(entry.BranchId, quantity));
            else
                isReadable = false;
        }

        if (!isReadable)
            return await ShowQuantityProblemsAsync(cancellationToken) ?? Page();

        ApiCallResult<ChangedMultiBranchOrderDto> result = await ReadAccessAsync(api.SetMultiBranchLineAsync(
            LocationId,
            new OrderEntryDto(productId, forAll!.Value, OrderUnit ?? Units.Each),
            adjustments,
            cancellationToken));
        if (result.Value is not null)
            return RedirectToPage(null, null, Here(), $"product-{productId}");

        // The API refuses quantities that the product can have only when the order can hold no more products, or when
        // how it is sold changed after the page opened.
        if (result.StatusCode == HttpStatusCode.BadRequest)
        {
            if (await ShowQuantityProblemsAsync(cancellationToken) is { } page)
                return page;
            ErrorMessage = Order.Lines.Length >= CallLimits.MaxOrderLines
                ? $"An Order can have up to {CallLimits.MaxOrderLines} products."
                : "Nothing was saved, because how the product is sold changed after this page opened. Check it now, then try again.";
        }

        if (result.StatusCode == HttpStatusCode.UnprocessableEntity)
            ErrorMessage = "Nothing was saved, because this product can't be ordered any more.";
        return await ShowFailureAsync(result.StatusCode, "Nothing was saved.", cancellationToken);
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
    internal MultiBranchLineDto? FindLine(Guid productId) =>
        Array.Find(Order.Lines, line => line.ProductId == productId);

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

    /// <summary>What a branch's box shows: what the rep typed, or its own quantity when it has one that still fits.</summary>
    internal string? EntryFor(int branchId)
    {
        if (HttpMethods.IsPost(Request.Method))
            return Entries.Find(entry => entry.BranchId == branchId)?.Quantity;
        return FindLine(Product!.Id) is { } line && line.Unit == Product.Measure.Unit &&
            Array.Find(line.Adjustments, adjustment => adjustment.BranchId == branchId) is { } own
                ? Units.Format(own.Quantity)
                : null;
    }

    /// <summary>What <see cref="QuantitySummary.Describe" /> says about the boxes, or null while one doesn't fit.</summary>
    internal string? SummarizeEntries()
    {
        MeasureDto measure = Product!.Measure;
        if (ReadQuantity(AllQuantity, 0m) is not { } forAll || FindProblem(measure, forAll) is not null)
            return null;
        decimal?[] each = [.. Order.ChosenIds.Select(id => ReadQuantity(EntryFor(id), forAll))];
        return each.Any(quantity => quantity is null || FindProblem(measure, quantity) is not null) ||
            each.All(quantity => quantity == 0m)
            ? null
            : QuantitySummary.Describe(forAll, measure.Unit, [.. each.Select(quantity => quantity!.Value)]);
    }

    private static decimal? ReadQuantity(string? text, decimal whenEmpty) =>
        string.IsNullOrWhiteSpace(text) ? whenEmpty : Units.Read(text);

    // Zero gives a branch none, which any product allows.
    private static string? FindProblem(MeasureDto measure, decimal? quantity) =>
        quantity == 0m ? null : measure.FindProblem(quantity);

    /// <summary>
    ///     Shows the open product again with what is wrong with its quantities. Returns null when nothing is, or when it is
    ///     no longer open.
    /// </summary>
    private async Task<IActionResult?> ShowQuantityProblemsAsync(CancellationToken cancellationToken)
    {
        IActionResult page = await ShowAsync(cancellationToken);
        if (page is not PageResult)
            return page;
        if (Product is not { Measure: var measure })
            return null;

        if (FindProblem(measure, ReadQuantity(AllQuantity, 0m)) is { } problem)
            ModelState.AddModelError(nameof(AllQuantity), problem);
        foreach (BranchEntry entry in Entries.Where(entry => !string.IsNullOrWhiteSpace(entry.Quantity)))
        {
            if (FindProblem(measure, Units.Read(entry.Quantity)) is { } wrong)
                ModelState.AddModelError(EntryName(entry.BranchId), wrong);
        }

        decimal? forAll = ReadQuantity(AllQuantity, 0m);
        if (ModelState.IsValid && Order.ChosenIds.All(id => ReadQuantity(EntryFor(id), forAll!.Value) == 0m))
            ModelState.AddModelError(nameof(AllQuantity), "Enter a quantity here, or for at least one branch");
        return ModelState.IsValid ? null : page;
    }

    /// <summary>What the message about a branch's quantity is stored under.</summary>
    internal static string EntryName(int branchId) =>
        string.Create(CultureInfo.InvariantCulture, $"branch-{branchId}");

    private async Task<IActionResult> ShowFailureAsync(
        HttpStatusCode? status, string whatFailed, CancellationToken cancellationToken)
    {
        switch (status)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound:
                return StaffAccessFilter.Failure(status);
            case HttpStatusCode.Conflict:
                return Leave($"{whatFailed} The multi-branch order was deleted after the page opened, or this Location was closed for good.");
        }

        ErrorMessage ??= status == HttpStatusCode.PreconditionFailed
            ? $"{whatFailed} One of the branches was closed for good, left the chain or was taken off after this page opened. Check the branches now."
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
        return RedirectToPage("./LocationHub", new { LocationId });
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        if (Search?.Length > CatalogLimits.MaxNameLength)
            return BadRequest();

        ApiCallResult<MultiBranchOrderDto> order = await ReadAccessAsync(
            api.GetMultiBranchOrderAsync(LocationId, cancellationToken));
        if (order.StatusCode == HttpStatusCode.Conflict)
            return Leave("You can't order for the branches here, because this Location is closed for good.");
        if (order.Value is null)
            return StaffAccessFilter.Failure(order.StatusCode);
        Order = order.Value;

        // Products need branches to go to.
        if (Order.ChosenIds.Length == 0)
            Step = BranchesStep;
        else if (Step is not (BranchesStep or ReviewStep))
            Step = ProductsStep;

        if (Step == BranchesStep && HttpMethods.IsGet(Request.Method))
            BranchIds = Order.IsStarted ? Order.ChosenIds : [.. Order.Branches.Select(branch => branch.Id)];
        if (Step != ProductsStep)
            return Page();

        if (ProductId is { } productId)
        {
            ApiCallResult<RepProductDto[]> products = await api.GetRepProductsAsync(LocationId, [productId], cancellationToken);
            if (products.Value is null)
                return StaffAccessFilter.Failure(products.StatusCode);
            Product = products.Value.SingleOrDefault(product => product.IsOrderable);
        }

        if (Product is not null)
        {
            if (HttpMethods.IsGet(Request.Method) && FindLine(Product.Id) is { } line &&
                line.Unit == Product.Measure.Unit)
                AllQuantity = Units.Format(line.Quantity);
            return Page();
        }

        ApiCallResult<RepCategoryDto[]> categories = await api.GetRepCategoriesAsync(cancellationToken);
        ApiCallResult<RepRangeDto[]> ranges = await api.GetRepRangesAsync(cancellationToken);
        ApiCallResult<RepProductMatchesDto> found = await api.FindRepProductsAsync(
            LocationId,
            Search,
            CategoryId,
            RangeId,
            Cursor,
            cancellationToken,
            excludeUnavailable: string.IsNullOrWhiteSpace(Search),
            separateAgreed: true,
            isForBranches: true);
        if (categories.Value is null)
            return StaffAccessFilter.Failure(categories.StatusCode);
        if (ranges.Value is null)
            return StaffAccessFilter.Failure(ranges.StatusCode);
        if (found.Value is null)
            return StaffAccessFilter.Failure(found.StatusCode);
        (Categories, Ranges, Found) = (categories.Value, ranges.Value, found.Value);
        return Page();
    }
}

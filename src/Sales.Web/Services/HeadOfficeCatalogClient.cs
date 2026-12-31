using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;

namespace Sales.Web.Services;

public sealed class HeadOfficeCatalogClient(HttpClient httpClient, ILogger<HeadOfficeCatalogClient> logger)
{
    private const string CategoriesPath = "/api/v1/staff/head-office/categories";
    private const string ProductsPath = "/api/v1/staff/head-office/products";
    private const string ProductListsPath = "/api/v1/staff/head-office/product-lists";

    private readonly SalesApiSender _sender = new(httpClient, logger);

    /// <summary>Reads a category, or the top of the tree when the id is null.</summary>
    public Task<ApiCallResult<CategoryPageDto>> GetCategoryAsync(
        int? categoryId, string? afterSku, CancellationToken cancellationToken) =>
        _sender.GetAfterAsync<CategoryPageDto>(
            categoryId is { } id ? CategoryPath(id) : CategoriesPath, afterSku, cancellationToken);

    /// <param name="rangeId">The Range to put it in, or null for none. Answers 400 when that is not active any more.</param>
    public Task<ApiCallResult<CatalogItemDto>> AddProductAsync(
        int categoryId,
        string sku,
        string name,
        decimal unitPrice,
        MeasureDto measure,
        int? rangeId,
        CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<CatalogItemDto>(
            $"{CategoryPath(categoryId)}/products",
            new { sku, name, unitPrice, measure = new { measure.Unit, measure.Minimum, measure.Step }, rangeId },
            cancellationToken);

    /// <param name="limit">The most products to list, or null for the usual page.</param>
    internal Task<ApiCallResult<FoundProductsDto>> SearchProductsAsync(
        ProductSearchDto search, string? afterSku, int? limit, CancellationToken cancellationToken) =>
        _sender.GetAsync<FoundProductsDto>(
            QueryHelpers.AddQueryString(
                ProductsPath,
                new Dictionary<string, string?>
                {
                    ["text"] = search.Text,
                    ["brandId"] = search.BrandId?.ToString(CultureInfo.InvariantCulture),
                    ["supplierId"] = search.SupplierId?.ToString(CultureInfo.InvariantCulture),
                    ["categoryId"] = search.CategoryId?.ToString(CultureInfo.InvariantCulture),
                    ["includeUnavailable"] = search.IncludeUnavailable ? "true" : "false",
                    ["notInRangeId"] = search.NotInRangeId?.ToString(CultureInfo.InvariantCulture),
                    ["after"] = afterSku,
                    ["limit"] = limit?.ToString(CultureInfo.InvariantCulture)
                }),
            cancellationToken);

    public Task<ApiCallResult<ProductDetailsDto>> GetProductAsync(
        Guid productId, CancellationToken cancellationToken) =>
        _sender.GetAsync<ProductDetailsDto>($"{ProductsPath}/{productId}", cancellationToken);

    /// <summary>Reads products in the order of their ids, without the details that only a product's own page shows.</summary>
    /// <param name="productIds">1 to <see cref="PromotionRules.MaxMixProducts" />.</param>
    internal Task<ApiCallResult<CatalogItemDto[]>> GetProductsAsync(
        IEnumerable<Guid> productIds, CancellationToken cancellationToken) =>
        _sender.GetAsync<CatalogItemDto[]>(
            QueryHelpers.AddQueryString(
                $"{ProductsPath}/summaries",
                productIds.Select(id => KeyValuePair.Create("productId", (string?)id.ToString()))),
            cancellationToken);

    public Task<ApiCallResult<CatalogItemDto>> ChangeBasePriceAsync(
        Guid productId, decimal price, decimal replacesPrice, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<CatalogItemDto>(
            $"{ProductsPath}/{productId}/base-price", new { price, replacesPrice }, cancellationToken);

    /// <summary>Gives a product a base price that starts on a later day.</summary>
    internal Task<ApiCallResult<ScheduledPriceDto>> SchedulePriceAsync(
        Guid productId, decimal price, DateOnly startsOn, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<ScheduledPriceDto>(
            $"{ProductsPath}/{productId}/scheduled-prices", new { price, startsOn }, cancellationToken);

    /// <summary>Cancels a price that has not started. One that has started or is gone is not found.</summary>
    internal Task<ApiCallResult<CancelledPriceDto>> CancelScheduledPriceAsync(
        Guid productId, DateOnly startsOn, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<CancelledPriceDto>(
            string.Create(CultureInfo.InvariantCulture, $"{ProductsPath}/{productId}/scheduled-prices/{startsOn:yyyy-MM-dd}"),
            cancellationToken);

    /// <summary>
    ///     Adds a quantity break. Answers 412 when the product is not sold by the unit now, 409 when it has a break from
    ///     this quantity already, and 400 when the quantity is not above the least that can be ordered.
    /// </summary>
    internal Task<ApiCallResult<QuantityBreakDto>> AddQuantityBreakAsync(
        Guid productId, decimal fromQuantity, decimal price, string unit, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<QuantityBreakDto>(
            $"{ProductsPath}/{productId}/quantity-breaks", new { fromQuantity, price, unit }, cancellationToken);

    /// <summary>Removes a quantity break. One that is gone already is not found.</summary>
    internal Task<ApiCallResult<RemovedQuantityBreakDto>> RemoveQuantityBreakAsync(
        Guid productId, decimal fromQuantity, string unit, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<RemovedQuantityBreakDto>(
            $"{ProductsPath}/{productId}/quantity-breaks/{Units.Format(fromQuantity)}?unit={Uri.EscapeDataString(unit)}",
            cancellationToken);

    /// <summary>Changes how a product is sold. Orders already submitted keep their unit.</summary>
    internal Task<ApiCallResult<CatalogItemDto>> SetMeasureAsync(
        Guid productId, MeasureDto measure, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<CatalogItemDto>(
            $"{ProductsPath}/{productId}/measure",
            new { measure.Unit, measure.Minimum, measure.Step },
            cancellationToken);

    /// <summary>
    ///     Marks a product as Active, Discontinuing, RunOut or TemporarilyUnavailable. RunOut needs the quantity that is
    ///     left and its unit, and answers 412 when the product is sold in another one now. TemporarilyUnavailable can have
    ///     the day it is expected back.
    /// </summary>
    /// <param name="bringBack">Whether to end the product's retirement. Without it, a retired product answers 409.</param>
    internal Task<ApiCallResult<MarkedProductDto>> MarkProductAsync(
        Guid productId,
        string markedAs,
        decimal? runOutQuantity,
        string unit,
        DateOnly? expectedBack,
        bool bringBack,
        CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<MarkedProductDto>(
            $"{ProductsPath}/{productId}/availability",
            new { markedAs, runOutQuantity, unit, expectedBack, bringBack },
            cancellationToken);

    /// <summary>Reads what retiring a product would do. The answer is a conflict when it is retired already.</summary>
    internal Task<ApiCallResult<ProductRetirementDto>> PreviewRetirementAsync(
        Guid productId, CancellationToken cancellationToken) =>
        _sender.GetAsync<ProductRetirementDto>($"{ProductsPath}/{productId}/retirement", cancellationToken);

    /// <summary>Retires a product. The answer is a conflict when it is retired already.</summary>
    internal Task<ApiCallResult<RetiredProductDto>> RetireProductAsync(
        Guid productId, CancellationToken cancellationToken) =>
        _sender.PostAsync<RetiredProductDto>($"{ProductsPath}/{productId}/retirement", cancellationToken);

    /// <summary>
    ///     Links a product to one that replaces it. Answers 400 when they are the same product, and 409 when the product
    ///     replaces the other one already.
    /// </summary>
    internal Task<ApiCallResult<ReplacementLinkDto>> LinkReplacementAsync(
        Guid productId, Guid replacementId, CancellationToken cancellationToken) =>
        _sender.PutAsync<ReplacementLinkDto>(
            $"{ProductsPath}/{productId}/replacements/{replacementId}", cancellationToken);

    /// <summary>Removes the link between a product and one that replaces it. It is not found when there is none.</summary>
    internal Task<ApiCallResult<ReplacementLinkDto>> UnlinkReplacementAsync(
        Guid productId, Guid replacementId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<ReplacementLinkDto>(
            $"{ProductsPath}/{productId}/replacements/{replacementId}", cancellationToken);

    /// <summary>Puts a product in a restriction group, or in none when the group is null.</summary>
    internal Task<ApiCallResult<ProductRestrictionDto>> SetRestrictionGroupAsync(
        Guid productId, int? restrictionGroupId, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ProductRestrictionDto>(
            $"{ProductsPath}/{productId}/restriction-group", new { restrictionGroupId }, cancellationToken);

    /// <summary>Marks or unmarks a product as watched by Head Office, with an optional note.</summary>
    internal Task<ApiCallResult<WatchedProductDto>> SetWatchedAsync(
        Guid productId, bool isWatched, string? note, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<WatchedProductDto>(
            $"{ProductsPath}/{productId}/watched", new { isWatched, note }, cancellationToken);

    /// <summary>
    ///     Replaces a product's profile, attributes, brands and supplier. The answer is a conflict when one of them has
    ///     been archived or deleted.
    /// </summary>
    internal Task<ApiCallResult<ProductClassificationDto>> SetClassificationAsync(
        Guid productId, ProductClassificationDto classification, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ProductClassificationDto>(
            $"{ProductsPath}/{productId}/classification", classification, cancellationToken);

    /// <param name="list">The list's name in the address: brands, suppliers, profiles or attributes.</param>
    internal Task<ApiCallResult<ProductListSummaryDto[]>> GetProductListAsync(
        string list, CancellationToken cancellationToken) =>
        _sender.GetAsync<ProductListSummaryDto[]>($"{ProductListsPath}/{list}", cancellationToken);

    internal Task<ApiCallResult<ProductListSummaryDto>> AddToProductListAsync(
        string list, string name, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<ProductListSummaryDto>($"{ProductListsPath}/{list}", new { name }, cancellationToken);

    internal Task<ApiCallResult<ProductListSummaryDto>> SetListEntryArchivedAsync(
        string list, int entryId, bool isArchived, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<ProductListSummaryDto>(
            $"{ListEntryPath(list, entryId)}/archived", new { isArchived }, cancellationToken);

    /// <summary>The answer is a conflict when a product has the entry.</summary>
    internal Task<ApiCallResult<ProductListSummaryDto>> DeleteListEntryAsync(
        string list, int entryId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<ProductListSummaryDto>(ListEntryPath(list, entryId), cancellationToken);

    public Task<ApiCallResult<CategoryMatchesDto>> SearchCategoriesAsync(
        string name, CancellationToken cancellationToken, bool includeArchived = false) =>
        _sender.GetAsync<CategoryMatchesDto>(
            QueryHelpers.AddQueryString(
                $"{CategoriesPath}/search",
                new Dictionary<string, string?>
                {
                    ["name"] = name, ["includeArchived"] = includeArchived ? "true" : null
                }),
            cancellationToken);

    public Task<ApiCallResult<CategoryLinkDto>> AddCategoryAsync(
        string name, int? parentId, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<CategoryLinkDto>(CategoriesPath, new { name, parentId }, cancellationToken);

    internal Task<ApiCallResult<CategoryLinkDto>> RenameCategoryAsync(
        int categoryId, string name, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<CategoryLinkDto>($"{CategoryPath(categoryId)}/name", new { name }, cancellationToken);

    /// <summary>Reads what moving a category under a parent would do, or to the top of the tree when it is null.</summary>
    internal Task<ApiCallResult<CategoryMoveDto>> PreviewCategoryMoveAsync(
        int categoryId, int? parentId, CancellationToken cancellationToken)
    {
        string path = $"{CategoryPath(categoryId)}/move";
        if (parentId is { } id)
            path = QueryHelpers.AddQueryString(path, "parentId", id.ToString(CultureInfo.InvariantCulture));
        return _sender.GetAsync<CategoryMoveDto>(path, cancellationToken);
    }

    /// <summary>Moves a category if that still moves as many subcategories and products as the preview said.</summary>
    internal Task<ApiCallResult<CategoryMoveDto>> MoveCategoryAsync(
        int categoryId, int? parentId, int subcategories, int products, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<CategoryMoveDto>(
            $"{CategoryPath(categoryId)}/move", new { parentId, subcategories, products }, cancellationToken);

    /// <summary>Reads what archiving a category would do, with its products going to the destination if one is given.</summary>
    internal Task<ApiCallResult<CategoryArchiveDto>> PreviewCategoryArchiveAsync(
        int categoryId, int? destinationId, CancellationToken cancellationToken)
    {
        string path = $"{CategoryPath(categoryId)}/archive";
        if (destinationId is { } id)
            path = QueryHelpers.AddQueryString(path, "destinationId", id.ToString(CultureInfo.InvariantCulture));
        return _sender.GetAsync<CategoryArchiveDto>(path, cancellationToken);
    }

    /// <summary>
    ///     Archives a category and everything beneath it, if that still affects as many subcategories and products as
    ///     the preview said.
    /// </summary>
    internal Task<ApiCallResult<CategoryArchiveDto>> ArchiveCategoryAsync(
        int categoryId, int? destinationId, int subcategories, int products, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<CategoryArchiveDto>(
            $"{CategoryPath(categoryId)}/archive", new { destinationId, subcategories, products }, cancellationToken);

    /// <summary>Makes a category active again. Refused while its parent is archived.</summary>
    internal Task<ApiCallResult<CategoryLinkDto>> UnarchiveCategoryAsync(
        int categoryId, CancellationToken cancellationToken) =>
        _sender.PostAsync<CategoryLinkDto>($"{CategoryPath(categoryId)}/unarchive", cancellationToken);

    /// <summary>
    ///     Reads the products directly in a category that match a search, or all of them when there is none. A page
    ///     holds as many as can be moved at once.
    /// </summary>
    internal Task<ApiCallResult<CategoryProductsDto>> GetCategoryProductsAsync(
        int categoryId, string? search, string? afterSku, CancellationToken cancellationToken) =>
        _sender.GetAsync<CategoryProductsDto>(
            QueryHelpers.AddQueryString(
                $"{CategoryPath(categoryId)}/products",
                new Dictionary<string, string?> { ["search"] = search, ["after"] = afterSku }),
            cancellationToken);

    /// <summary>Moves products that are directly in the category to another one.</summary>
    internal Task<ApiCallResult<MovedProductsDto>> MoveProductsAsync(
        int categoryId, int destinationId, Guid[] productIds, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<MovedProductsDto>(
            $"{CategoryPath(categoryId)}/products/move", new { destinationId, productIds }, cancellationToken);

    private static string CategoryPath(int categoryId) =>
        string.Create(CultureInfo.InvariantCulture, $"{CategoriesPath}/{categoryId}");

    private static string ListEntryPath(string list, int entryId) =>
        string.Create(CultureInfo.InvariantCulture, $"{ProductListsPath}/{list}/{entryId}");
}

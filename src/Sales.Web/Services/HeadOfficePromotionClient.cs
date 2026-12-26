using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;

namespace Sales.Web.Services;

/// <summary>A Buy X Get Y promotion to create.</summary>
/// <param name="TriggerProductId">The product to buy, or null when it is any product of a Range.</param>
/// <param name="TriggerUnit">What the quantity to buy is in, as Head Office saw it. Each for a Range.</param>
/// <param name="RewardPrice">Null for a free reward.</param>
/// <param name="MaxRepeats">How often one Order can earn the reward, or null without a limit.</param>
/// <param name="SeenOverlaps">
///     The promotions that Head Office knows beat this one. If any other does, it is not added. This is the same for every
///     kind of promotion.
/// </param>
public sealed record NewPromotionDto(
    string Name,
    Guid? TriggerProductId,
    int? TriggerRangeId,
    decimal TriggerQuantity,
    string TriggerUnit,
    Guid RewardProductId,
    decimal RewardQuantity,
    string RewardUnit,
    decimal? RewardPrice,
    int? MaxRepeats,
    PromotionReachDto Reach,
    int[] SeenOverlaps);

/// <summary>A Bundle promotion to create.</summary>
/// <param name="Price">What one set of the items costs, without tax.</param>
public sealed record NewBundleDto(
    string Name, decimal Price, NewBundleItemDto[] Items, PromotionReachDto Reach, int[] SeenOverlaps);

/// <param name="Unit">What the quantity is in, as Head Office saw it.</param>
public sealed record NewBundleItemDto(Guid ProductId, decimal Quantity, string Unit);

/// <summary>A Mix and Match promotion to create, from a Range, a category or a list of products.</summary>
/// <param name="Price">What the quantity costs together, without tax.</param>
public sealed record NewMixAndMatchDto(
    string Name,
    int Quantity,
    decimal Price,
    int? RangeId,
    int? CategoryId,
    Guid[] ProductIds,
    PromotionReachDto Reach,
    int[] SeenOverlaps);

/// <summary>A Spend Threshold promotion to create. Both amounts are without tax.</summary>
public sealed record NewSpendThresholdDto(
    string Name, decimal MinimumSpend, decimal Discount, PromotionReachDto Reach, int[] SeenOverlaps);

public sealed record ChangedPromotionDto(int Id);

public sealed class HeadOfficePromotionClient(HttpClient httpClient, ILogger<HeadOfficePromotionClient> logger)
{
    private const string PromotionsPath = "/api/v1/staff/head-office/promotions";

    private readonly SalesApiSender _sender = new(httpClient, logger);

    /// <summary>Lists the promotions with one of the <see cref="PromotionStatusNames" />.</summary>
    /// <param name="after">The ended promotion to continue after, or null for the first page.</param>
    public Task<ApiCallResult<PromotionPageDto>> GetPromotionsAsync(
        string status, int? after, CancellationToken cancellationToken) =>
        _sender.GetAsync<PromotionPageDto>(
            QueryHelpers.AddQueryString(PromotionsPath, new Dictionary<string, string?>
            {
                ["status"] = status,
                ["after"] = after?.ToString(CultureInfo.InvariantCulture)
            }),
            cancellationToken);

    /// <summary>Reads the Price Tiers and Customers that a new promotion can be for.</summary>
    /// <param name="find">Part of the name of Customers to find, or null to find none.</param>
    /// <param name="chosenIds">
    ///     The Customers that are chosen already, at most <see cref="PromotionRules.MaxCustomers" />.
    /// </param>
    public Task<ApiCallResult<AudienceChoicesDto>> GetAudienceChoicesAsync(
        string? find, IEnumerable<int> chosenIds, CancellationToken cancellationToken) =>
        _sender.GetAsync<AudienceChoicesDto>(
            QueryHelpers.AddQueryString($"{PromotionsPath}/audience-choices",
            [
                KeyValuePair.Create("find", find),
                .. chosenIds.Select(id =>
                    KeyValuePair.Create("customerIds", (string?)id.ToString(CultureInfo.InvariantCulture)))
            ]),
            cancellationToken);

    /// <summary>
    ///     Answers 409 when a live or scheduled promotion has the name, 404 when a product or the Range is gone, and
    ///     412 when a product is sold by another unit now.
    /// </summary>
    public Task<ApiCallResult<AddedPromotionDto>> AddPromotionAsync(
        NewPromotionDto promotion, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<AddedPromotionDto>(PromotionsPath, promotion, cancellationToken);

    /// <summary>
    ///     Answers 409 when a live or scheduled promotion has the name, 404 when a product is gone, and 412 when a
    ///     product is sold by another unit now.
    /// </summary>
    public Task<ApiCallResult<AddedPromotionDto>> AddBundleAsync(
        NewBundleDto bundle, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<AddedPromotionDto>($"{PromotionsPath}/bundles", bundle, cancellationToken);

    /// <summary>
    ///     Answers 409 when a live or scheduled promotion has the name, 404 when the Range, the category or a product
    ///     is gone, 412 when a product is not sold as Each, and 400 when the dearest products cost no more than the price.
    /// </summary>
    public Task<ApiCallResult<AddedPromotionDto>> AddMixAndMatchAsync(
        NewMixAndMatchDto mix, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<AddedPromotionDto>($"{PromotionsPath}/mix-and-match", mix, cancellationToken);

    /// <summary>Answers 409 when a live or scheduled promotion has the name.</summary>
    public Task<ApiCallResult<AddedPromotionDto>> AddSpendThresholdAsync(
        NewSpendThresholdDto threshold, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<AddedPromotionDto>($"{PromotionsPath}/spend-thresholds", threshold, cancellationToken);

    /// <summary>Ends a promotion now, or stops a scheduled one from starting. Doing it twice is safe.</summary>
    public Task<ApiCallResult<ChangedPromotionDto>> EndPromotionAsync(
        int promotionId, CancellationToken cancellationToken) =>
        _sender.PostAsync<ChangedPromotionDto>(
            string.Create(CultureInfo.InvariantCulture, $"{PromotionsPath}/{promotionId}/end"), cancellationToken);
}

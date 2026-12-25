using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;

namespace Sales.Web.Services;

public sealed class HeadOfficePriceTierClient(HttpClient httpClient, ILogger<HeadOfficePriceTierClient> logger)
{
    private const string TiersPath = "/api/v1/staff/head-office/price-tiers";

    private readonly SalesApiSender _sender = new(httpClient, logger);

    public Task<ApiCallResult<PriceTierDto[]>> GetTiersAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<PriceTierDto[]>(TiersPath, cancellationToken);

    /// <summary>Answers 409 when another tier has the name, as renaming does.</summary>
    /// <param name="percentOff">Null for a price-list tier.</param>
    public Task<ApiCallResult<PriceTierDto>> AddTierAsync(
        string name, decimal? percentOff, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<PriceTierDto>(TiersPath, new { name, percentOff }, cancellationToken);

    /// <summary>Reads a tier with one page of the products that it has its own price for.</summary>
    public Task<ApiCallResult<PriceTierPricesDto>> GetTierAsync(
        int tierId, string? afterSku, CancellationToken cancellationToken) =>
        _sender.GetAfterAsync<PriceTierPricesDto>(TierPath(tierId), afterSku, cancellationToken);

    public Task<ApiCallResult<PriceTierNameDto>> RenameTierAsync(
        int tierId, string name, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<PriceTierNameDto>($"{TierPath(tierId)}/name", new { name }, cancellationToken);

    public Task<ApiCallResult<PriceTierPercentOffDto>> SetPercentOffAsync(
        int tierId, decimal percentOff, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<PriceTierPercentOffDto>(
            $"{TierPath(tierId)}/percent-off", new { percentOff }, cancellationToken);

    /// <summary>Reads what products cost in the tier, whether or not it has its own price for them.</summary>
    /// <param name="productIds">At most <see cref="PriceTierRules.MaxProductsAtOnce" />.</param>
    public Task<ApiCallResult<PriceTierPricesDto>> GetPricesAsync(
        int tierId, IEnumerable<Guid> productIds, CancellationToken cancellationToken) =>
        _sender.GetAsync<PriceTierPricesDto>(
            QueryHelpers.AddQueryString(
                $"{TierPath(tierId)}/prices",
                productIds.Select(id => KeyValuePair.Create("productId", (string?)id.ToString()))),
            cancellationToken);

    /// <summary>
    ///     Saves the tier's own terms for some products, all together or not at all. Answers 412 when a product is sold by
    ///     another unit now, and 409 when the reader did not see the current terms.
    /// </summary>
    public Task<ApiCallResult<SavedTierTermsDto>> SetTermsAsync(
        int tierId, IReadOnlyCollection<TierTermsChangeDto> products, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<SavedTierTermsDto>($"{TierPath(tierId)}/prices", new { products }, cancellationToken);

    /// <summary>Reads the tiers that a Customer has, with every tier to choose from and some prices.</summary>
    public Task<ApiCallResult<CustomerPriceTiersDto>> GetCustomerTiersAsync(
        int customerId, CancellationToken cancellationToken) =>
        _sender.GetAsync<CustomerPriceTiersDto>(CustomerTiersPath(customerId), cancellationToken);

    /// <summary>
    ///     Replaces the tiers that a Customer has, for all its Locations. Answers 409 when the reader did not see the
    ///     current ones.
    /// </summary>
    public Task<ApiCallResult<SetCustomerPriceTiersDto>> SetCustomerTiersAsync(
        int customerId, SetCustomerPriceTiersDto tiers, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<SetCustomerPriceTiersDto>(CustomerTiersPath(customerId), tiers, cancellationToken);

    private static string CustomerTiersPath(int customerId) =>
        string.Create(CultureInfo.InvariantCulture, $"/api/v1/staff/head-office/customers/{customerId}/price-tiers");

    private static string TierPath(int tierId) => string.Create(CultureInfo.InvariantCulture, $"{TiersPath}/{tierId}");
}

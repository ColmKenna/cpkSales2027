using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;

namespace Sales.Web.Services;

public sealed class HeadOfficeLocationProfileClient(
    HttpClient httpClient, ILogger<HeadOfficeLocationProfileClient> logger)
{
    private const string ProfilesPath = "/api/v1/staff/head-office/location-profiles";

    private readonly SalesApiSender _sender = new(httpClient, logger);

    public Task<ApiCallResult<LocationProfileDto[]>> GetProfilesAsync(CancellationToken cancellationToken) =>
        _sender.GetAsync<LocationProfileDto[]>(ProfilesPath, cancellationToken);

    /// <summary>Answers 409 when another profile has the name, as renaming does.</summary>
    public Task<ApiCallResult<LocationProfileDto>> AddProfileAsync(string name, CancellationToken cancellationToken) =>
        _sender.PostJsonAsync<LocationProfileDto>(ProfilesPath, new { name }, cancellationToken);

    public Task<ApiCallResult<LocationProfileDetailsDto>> GetProfileAsync(
        int profileId, string? afterSku, CancellationToken cancellationToken) =>
        _sender.GetAfterAsync<LocationProfileDetailsDto>(ProfilePath(profileId), afterSku, cancellationToken);

    public Task<ApiCallResult<LocationProfileNameDto>> RenameProfileAsync(
        int profileId, string name, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<LocationProfileNameDto>(
            $"{ProfilePath(profileId)}/name", new { name }, cancellationToken);

    public Task<ApiCallResult<LocationProfileImpactDto>> PreviewVisitsAsync(
        int profileId, int? everyWeeks, int? minutes, CancellationToken cancellationToken) =>
        _sender.GetAsync<LocationProfileImpactDto>(
            QueryHelpers.AddQueryString($"{ProfilePath(profileId)}/visits/impact", new Dictionary<string, string?>
            {
                ["everyWeeks"] = everyWeeks?.ToString(CultureInfo.InvariantCulture),
                ["minutes"] = minutes?.ToString(CultureInfo.InvariantCulture)
            }),
            cancellationToken);

    /// <summary>Saves both visit defaults, if that affects as many Locations as expected. Otherwise answers 409.</summary>
    public Task<ApiCallResult<VisitDefaultsDto>> SetVisitsAsync(
        int profileId,
        int? everyWeeks,
        int? minutes,
        LocationProfileImpactDto expected,
        CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<VisitDefaultsDto>(
            $"{ProfilePath(profileId)}/visits",
            new { everyWeeks, minutes, expected.Locations, expected.Affected },
            cancellationToken);

    public Task<ApiCallResult<LocationProfileThresholdDto>> GetThresholdAsync(
        int profileId, Guid productId, CancellationToken cancellationToken) =>
        _sender.GetAsync<LocationProfileThresholdDto>(ThresholdPath(profileId, productId), cancellationToken);

    /// <param name="threshold">Null for taking the threshold away.</param>
    public Task<ApiCallResult<LocationProfileImpactDto>> PreviewThresholdAsync(
        int profileId, Guid productId, decimal? threshold, CancellationToken cancellationToken) =>
        _sender.GetAsync<LocationProfileImpactDto>(
            QueryHelpers.AddQueryString(
                $"{ThresholdPath(profileId, productId)}/impact",
                new Dictionary<string, string?> { ["threshold"] = threshold?.ToString(CultureInfo.InvariantCulture) }),
            cancellationToken);

    /// <summary>
    ///     Saves a product's threshold, or takes it away when it is null. Answers 412 when the product is sold by another
    ///     unit now, and 409 when the change does not affect as many Locations as expected.
    /// </summary>
    public Task<ApiCallResult<SavedThresholdDto>> SetThresholdAsync(
        int profileId,
        Guid productId,
        decimal? threshold,
        string unit,
        LocationProfileImpactDto expected,
        CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<SavedThresholdDto>(
            ThresholdPath(profileId, productId),
            new { threshold, unit, expected.Locations, expected.Affected },
            cancellationToken);

    private static string ProfilePath(int profileId) =>
        string.Create(CultureInfo.InvariantCulture, $"{ProfilesPath}/{profileId}");

    private static string ThresholdPath(int profileId, Guid productId) =>
        $"{ProfilePath(profileId)}/thresholds/{productId}";
}

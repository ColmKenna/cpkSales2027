using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;

namespace Sales.Web.Services;

public sealed class HeadOfficeGeographyClient(HttpClient httpClient, ILogger<HeadOfficeGeographyClient> logger)
{
    private const string GeographyPath = "/api/v1/staff/head-office/geography";

    private readonly SalesApiSender _sender = new(httpClient, logger);

    public Task<ApiCallResult<GeographyDto>> GetGeographyAsync(
        int? regionId, int? countyId, string? after, CancellationToken cancellationToken)
    {
        string path = QueryHelpers.AddQueryString(GeographyPath, new Dictionary<string, string?>
        {
            ["regionId"] = regionId?.ToString(CultureInfo.InvariantCulture),
            ["countyId"] = countyId?.ToString(CultureInfo.InvariantCulture),
            ["after"] = after
        });
        return _sender.GetAsync<GeographyDto>(path, cancellationToken);
    }

    public Task<ApiCallResult<PlaceDto>> AddPlaceAsync(
        string name, int? regionId, int? countyId, CancellationToken cancellationToken)
    {
        GeographyLevel level = GeographyLevel.Under(regionId, countyId)
            ?? throw new ArgumentException("A county needs its region.", nameof(countyId));
        return _sender.PostJsonAsync<PlaceDto>(
            $"{GeographyPath}/{level.RouteSegment}", new { name, regionId, countyId }, cancellationToken);
    }

    public Task<ApiCallResult<TownMatchesDto>> FindTownsAsync(string startsWith, CancellationToken cancellationToken) =>
        _sender.GetAsync<TownMatchesDto>(
            QueryHelpers.AddQueryString($"{GeographyPath}/towns", "startsWith", startsWith), cancellationToken);

    public Task<ApiCallResult<TownDetailsDto>> GetTownAsync(int townId, CancellationToken cancellationToken) =>
        _sender.GetAsync<TownDetailsDto>(TownPath(townId), cancellationToken);

    /// <summary>Sets where a town is, or takes its position away when there is none.</summary>
    public Task<ApiCallResult<TownDetailsDto>> SetTownPositionAsync(
        int townId, PositionDto? position, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<TownDetailsDto>($"{TownPath(townId)}/position", new { position }, cancellationToken);

    /// <summary>Archives a town, so that new locations can't be in it, or makes it active again.</summary>
    public Task<ApiCallResult<TownDetailsDto>> SetTownArchivedAsync(
        int townId, bool isArchived, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<TownDetailsDto>($"{TownPath(townId)}/archived", new { isArchived }, cancellationToken);

    /// <summary>Deletes a town. Refused while anything depends on it.</summary>
    public Task<ApiCallResult<TownDetailsDto>> DeleteTownAsync(int townId, CancellationToken cancellationToken) =>
        _sender.DeleteAsync<TownDetailsDto>(TownPath(townId), cancellationToken);

    /// <summary>Reads where a town could go and, once a county is chosen, what moving it there would do.</summary>
    public Task<ApiCallResult<TownMoveFormDto>> PreviewTownMoveAsync(
        int townId, int? countyId, CancellationToken cancellationToken) =>
        _sender.GetAsync<TownMoveFormDto>(
            QueryHelpers.AddQueryString(
                $"{TownPath(townId)}/move",
                new Dictionary<string, string?> { ["countyId"] = countyId?.ToString(CultureInfo.InvariantCulture) }),
            cancellationToken);

    /// <summary>Moves a town to another county, if that still does what was agreed to.</summary>
    public Task<ApiCallResult<TownDetailsDto>> MoveTownAsync(
        int townId, int countyId, AgreedTownMoveDto agreed, CancellationToken cancellationToken) =>
        _sender.PutJsonAsync<TownDetailsDto>($"{TownPath(townId)}/county", new { countyId, agreed }, cancellationToken);

    private static string TownPath(int townId) =>
        string.Create(CultureInfo.InvariantCulture, $"{GeographyPath}/towns/{townId}");
}

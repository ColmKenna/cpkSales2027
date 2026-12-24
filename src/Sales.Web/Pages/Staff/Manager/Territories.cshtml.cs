using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>Who owns each region, county, town and location. A town's id alone lists its locations.</summary>
public sealed class TerritoriesModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int? RegionId { get; set; }
    [BindProperty(SupportsGet = true)] public int? CountyId { get; set; }
    [BindProperty(SupportsGet = true)] public int? TownId { get; set; }
    [BindProperty(SupportsGet = true)] public string? After { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public TerritoryPageDto Territories { get; private set; } = null!;

    /// <summary>The place whose contents are listed, or null for the list of regions.</summary>
    public CoveredPlaceDto? Parent => Territories.Path.LastOrDefault();

    /// <summary>What the page lists, such as "Town" and "Towns".</summary>
    public (string One, string Many) Listed =>
        TownId.HasValue ? ("Location", "Locations")
        : CountyId.HasValue ? ("Town", "Towns")
        : RegionId.HasValue ? ("County", "Counties")
        : ("Region", "Regions");

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<TerritoryPageDto> result = await ReadAccessAsync(TownId is { } townId
            ? api.GetTownCoverageAsync(townId, After, cancellationToken)
            : api.GetTerritoriesAsync(RegionId, CountyId, After, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Territories = result.Value;
        return Page();
    }

    /// <summary>
    ///     The route values that open the contents of the last place in a path. An empty path opens the regions.
    /// </summary>
    public static Dictionary<string, string> RouteTo(IEnumerable<CoveredPlaceDto> path)
    {
        Dictionary<string, string> ids = path.ToDictionary(
            place => $"{place.Level.ToLowerInvariant()}Id", place => place.Id.ToString(CultureInfo.InvariantCulture));
        return ids.TryGetValue("townId", out string? townId) ? new() { ["townId"] = townId } : ids;
    }
}

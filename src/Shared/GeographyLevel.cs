namespace Sales;

/// <summary>
///     One level of the region, county and town hierarchy. Sales.Api and Sales.Web share it so that they
///     agree on which level sits under which parents, its route segment and the length of a name.
/// </summary>
internal sealed record GeographyLevel(string Name, string Plural, string RouteSegment)
{
    public const int MaxNameLength = 100;

    public static GeographyLevel Region { get; } = new("region", "Regions", "regions");
    public static GeographyLevel County { get; } = new("county", "Counties", "counties");
    public static GeographyLevel Town { get; } = new("town", "Towns", "towns");

    /// <summary>The level below this one, or null for a town.</summary>
    public GeographyLevel? Below => this == Region ? County : this == County ? Town : null;

    /// <summary>
    ///     The level that sits directly under the given parents, or null when a county is given without its
    ///     region.
    /// </summary>
    public static GeographyLevel? Under(int? regionId, int? countyId) => (regionId, countyId) switch
    {
        (null, null) => Region,
        (not null, null) => County,
        (not null, not null) => Town,
        _ => null
    };
}

namespace Sales.Web.Services;

/// <param name="Count">How many open locations in it have no rep, also those on another page.</param>
/// <param name="Closed">How many more without a rep are closed for good. They are not listed.</param>
/// <param name="Locations">Those on this page.</param>
public sealed record UnassignedTownDto(TownDto Town, int Count, int Closed, BatchLocationDto[] Locations)
{
    /// <summary>How many locations go to the rep whom the town is assigned to.</summary>
    public int Moving => Count + Closed;
}

/// <param name="Area">What the manager looks after. Empty until they choose, and then every location is listed.</param>
/// <param name="InArea">How many locations in that area have no rep.</param>
/// <param name="Everywhere">How many have none in all.</param>
/// <param name="Next">The location to continue after. Null on the last page.</param>
public sealed record UnassignedLocationPageDto(
    ScopeAreaDto[] Area, int InArea, int Everywhere, UnassignedTownDto[] Towns, int? Next);

/// <param name="Areas">The regions, each followed by its counties.</param>
/// <param name="Chosen">Those that the manager looks after. A region stands for all its counties.</param>
public sealed record ManagedAreaChoicesDto(ScopeAreaDto[] Areas, PlaceKeyDto[] Chosen);

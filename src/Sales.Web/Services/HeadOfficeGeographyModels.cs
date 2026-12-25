namespace Sales.Web.Services;

/// <param name="IsArchived">Only a town can be archived.</param>
public sealed record PlaceDto(int Id, string Name, bool IsArchived);
public sealed record GeographyDto(PlaceDto? Region, PlaceDto? County, PlaceDto[] Items, string? Next);

public sealed record TownDto(int Id, string Name, string County, string Region);

/// <param name="Position">Null while Head Office has not set it.</param>
/// <param name="CanDelete">Whether nothing depends on the town, so that it need not be archived instead.</param>
public sealed record TownDetailsDto(
    TownDto Town,
    int RegionId,
    int CountyId,
    PositionDto? Position,
    bool IsArchived,
    int LocationCount,
    bool CanDelete);
public sealed record TownMatchesDto(TownDto[] Items, bool HasMore);

public sealed record CountyChoiceDto(int Id, string Name, string Region);

/// <param name="Following">How many locations go from the rep in From to the one in To.</param>
/// <param name="From">Who owns the county that the town is in. Null when nobody does.</param>
/// <param name="To">Who owns the county that it would move to. Null when nobody does.</param>
/// <param name="IsTownAssigned">Whether the town has its own rep, who then keeps it.</param>
/// <param name="Kept">The locations that stay with their rep because of a more specific assignment.</param>
public sealed record TownMoveImpactDto(
    int Locations,
    int Following,
    EffectiveOwnerDto? From,
    EffectiveOwnerDto? To,
    bool IsTownAssigned,
    OwnedLocationsDto[] Kept)
{
    /// <summary>What happens to the rep that comes with the county, or null when no location depends on it.</summary>
    public string? RepChange =>
        IsTownAssigned || (Locations > 0 && Following == 0) ? null
        : From?.RepId != To?.RepId ? $"Primary Rep changes from {From?.RepName ?? "Unassigned"} to {To?.RepName ?? "Unassigned"}"
        : From is null ? "Primary Rep stays Unassigned"
        : $"Primary Rep stays {From.RepName}";
}

/// <param name="Destination">Null until a county is chosen.</param>
/// <param name="IsNameTaken">Whether the chosen county already has another town with this name.</param>
public sealed record TownMoveFormDto(
    TownDetailsDto Details,
    CountyChoiceDto[] Counties,
    CountyChoiceDto? Destination,
    bool IsNameTaken,
    TownMoveImpactDto? Impact);

/// <summary>What the person was shown before confirming a move.</summary>
public sealed record AgreedTownMoveDto(
    int FromCountyId, int Locations, int Following, string? FromRepId, string? ToRepId);

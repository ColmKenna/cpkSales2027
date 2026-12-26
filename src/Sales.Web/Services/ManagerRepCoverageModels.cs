using System.Globalization;

namespace Sales.Web.Services;

/// <param name="IsCurrent">False for someone who is no longer a rep.</param>
/// <param name="Locations">How many locations they own now.</param>
public sealed record RepListItemDto(RepDto Rep, bool IsCurrent, int Locations);

/// <param name="ParentId">The region of a county or the county of a town. Null for a region.</param>
/// <param name="Within">What it is in. Null for a region.</param>
/// <param name="Locations">Every location in it.</param>
/// <param name="CarvedOut">Those that others own.</param>
public sealed record HeldTerritoryDto(
    PlaceKeyDto Place,
    int? ParentId,
    string Name,
    string? Within,
    DateTimeOffset Since,
    int Locations,
    OwnedLocationsDto[] CarvedOut)
{
    /// <summary>Such as "County, Leinster".</summary>
    public string KindText => Within is null ? Place.Level : $"{Place.Level}, {Within}";

    /// <summary>The route values that open what is in it on the Territories page.</summary>
    public Dictionary<string, string> Route
    {
        get
        {
            string id = Place.Id.ToString(CultureInfo.InvariantCulture);
            return Place.Level switch
            {
                "Region" => new() { ["regionId"] = id },
                "County" => new()
                {
                    ["regionId"] = ParentId!.Value.ToString(CultureInfo.InvariantCulture), ["countyId"] = id
                },
                _ => new() { ["townId"] = id }
            };
        }
    }
}

/// <param name="Matching">How many locations it matches now. None once it has ended.</param>
public sealed record RepSpecialistDto(SpecialistSummaryDto Assignment, int Matching);

/// <summary>What a rep gained or lost at one moment, in Irish time.</summary>
/// <param name="Kind">Gained, Lost, Assigned or Ended. No location changed owner in the last two.</param>
/// <param name="Other">Who had the locations before or has them after, or null for nobody.</param>
/// <param name="Level">What was assigned. Null for a batch.</param>
/// <param name="Place">Null for a batch and for several locations that were assigned one by one.</param>
/// <param name="Batch">The batch that was made then, or reversed.</param>
/// <param name="TownMove">Where the town in <paramref name="Place" /> moved, when that is the reason.</param>
public sealed record CoverageChangeDto(
    DateTimeOffset At,
    string Kind,
    int Locations,
    string? Other,
    string? Level,
    string? Place,
    BatchLinkDto? Batch,
    bool IsReversal,
    CountyChangeDto? TownMove)
{
    public string OtherText => Other ?? "nobody";

    /// <summary>Why it happened, unless that was a batch.</summary>
    public string ReasonText => TownMove is { } move ? $"{Place} moved from {move.FromCounty} to {move.ToCounty}"
        : Place is null ? "Locations assigned one by one"
        : $"{Place} ({Level})";
}

/// <param name="Owned">How many locations the rep owns now.</param>
/// <param name="Assigned">How many locations are assigned to them one by one.</param>
/// <param name="Locations">The first of those.</param>
/// <param name="Changes">The latest first.</param>
/// <param name="AllChanges">How many there are, also those left out.</param>
public sealed record RepCoverageDto(
    int Owned,
    HeldTerritoryDto[] Territories,
    int Assigned,
    BatchLocationDto[] Locations,
    RepSpecialistDto[] Specialists,
    CoverageChangeDto[] Changes,
    int AllChanges);

public sealed record RepCoverageDetailsDto(RepDto Rep, bool IsCurrent, RepCoverageDto Coverage);

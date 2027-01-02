using System.Globalization;

namespace Sales.Web.Services;

public sealed record RepPermissionsDto(string Id, string Name, string? Email, string[] ActiveGroups);
public sealed record PermissionChangeDto(string Rep, string Group);

/// <param name="Percent">How many % the rep may take off a price. It is 0 when they cannot lower any.</param>
/// <param name="FreePerMonth">How much the rep may give free of charge in a month. It is 0 when they cannot give any.</param>
public sealed record RepAllowanceDto(string Id, string Name, string? Email, decimal Percent, int FreePerMonth);

/// <param name="Minutes">How long the rep works on a day.</param>
/// <param name="TravelMinutes">The Travel Allowance for each visit.</param>
public sealed record RepWorkingDayDto(string Id, string Name, string? Email, int Minutes, int TravelMinutes)
{
    /// <summary>The Working Day in hours, such as "7.5".</summary>
    public string HoursText => Units.Format(Minutes / 60m);
}

/// <param name="IsActive">Null when the rep has no permission for the group.</param>
public sealed record GroupPermissionDto(int Id, string Name, bool IsArchived, bool? IsActive, int DraftLines);
public sealed record RepPermissionDetailsDto(string Id, string Name, GroupPermissionDto[] Groups);

/// <param name="ActiveRanges">The names of the active Ranges that the rep has. Without any, the rep has every Range.</param>
public sealed record RepRangesDto(string Id, string Name, string? Email, string[] ActiveRanges);

/// <summary>A Range that a rep has or could have.</summary>
public sealed record RangeChoiceDto(int Id, string Name, bool IsArchived, bool IsAssigned);

/// <param name="Ranges">Every active Range, and the archived ones that the rep still has.</param>
public sealed record RepRangeDetailsDto(string Id, string Name, RangeChoiceDto[] Ranges);

public sealed record RepDto(string Id, string Name, string? Email)
{
    /// <summary>The name with the email address, because two reps can have the same name.</summary>
    public string Label => Email is null || Email == Name ? Name : $"{Name} ({Email})";
}

public sealed record EffectiveOwnerDto(string RepId, string RepName, string ViaLevel, string ViaName);

/// <param name="Level">Region, County, Town or Location.</param>
/// <param name="Customer">The customer that a location belongs to. Null for other places.</param>
public sealed record CoveredPlaceDto(int Id, string Level, string Name, string? Customer, EffectiveOwnerDto? Owner)
{
    public bool IsLocation => Level == "Location";
    public bool IsAssignedDirectly => Owner?.ViaLevel == Level;

    public string OwnerText => Owner is null ? "Unassigned"
        : IsAssignedDirectly ? $"{Owner.RepName} (assigned directly)"
        : $"{Owner.RepName} (via {Owner.ViaName})";
}

public sealed record TerritoryPageDto(CoveredPlaceDto[] Path, CoveredPlaceDto[] Items, string? Next);
public sealed record OwnedLocationsDto(string? RepId, string? RepName, int Count);
public sealed record AssignmentImpactDto(OwnedLocationsDto[] Moving, int Unchanged, OwnedLocationsDto[] Excepted)
{
    /// <summary>The open visits at the locations that go from one rep to another.</summary>
    public MovingVisitsDto Visits { get; init; } = new(0, []);
}
public sealed record AssignmentFormDto(CoveredPlaceDto[] Path, RepDto[] Reps, RepDto? Rep, AssignmentImpactDto? Impact);
public sealed record AssignedPlaceDto(CoveredPlaceDto[] Path, RepDto Rep);
public sealed record ExpectedMoveDto(string? RepId, int Count);

public sealed record BatchLinkDto(int Id, string Name);

/// <summary>The time in which one assignment reached a location, in Irish time.</summary>
/// <param name="Level">What the rep was assigned to: Region, County, Town or Location.</param>
/// <param name="Until">When it stopped reaching the location, or null while it still does.</param>
/// <param name="Effect">OwnerNow, OwnerBefore or NeverOwner.</param>
/// <param name="Batch">The batch that made the assignment, if any.</param>
public sealed record AssignmentPeriodDto(
    string RepName,
    string Level,
    string Place,
    DateTimeOffset From,
    DateTimeOffset? Until,
    string Effect,
    BatchLinkDto? Batch)
{
    public string PlaceText => Level == "Location" ? "This Location" : $"{Place} ({Level})";

    public string EffectText => Effect switch
    {
        "OwnerNow" => "Owner now",
        "OwnerBefore" => "Owner before",
        _ => "Never the owner"
    };
}

public sealed record CountyChangeDto(string FromCounty, string ToCounty, DateTimeOffset At);

/// <param name="Brands">The brands that they are there for. Empty when the scope names none.</param>
public sealed record LocationSpecialistDto(int AssignmentId, string RepName, string[] Brands)
{
    public string Text => Brands.Length == 0 ? "Specialist" : $"Specialist for {string.Join(", ", Brands)}";
}

/// <param name="VisitsDue">Its visits that are overdue, due now or still to come, first deadline first.</param>
/// <param name="Specialists">Who is attached to the location besides its owner.</param>
public sealed record LocationCoverageDto(
    CoveredPlaceDto[] Path,
    LocationVisitsDto Visits,
    VisitDueDto[] VisitsDue,
    LocationSpecialistDto[] Specialists,
    AssignmentPeriodDto[] Assignments,
    CountyChangeDto[] TownMoves);

/// <summary>Any region, county, town or location.</summary>
public sealed record PlaceKeyDto(string Level, int Id)
{
    private static readonly string[] _levels = ["Region", "County", "Town", "Location"];

    /// <summary>Reads what ToString writes, such as "County-5". Returns null for anything else.</summary>
    public static PlaceKeyDto? Parse(string text) =>
        text.Split('-') is [var level, var number] && _levels.Contains(level, StringComparer.Ordinal) &&
        int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int id)
            ? new PlaceKeyDto(level, id)
            : null;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Level}-{Id}");
}

/// <param name="Within">What the place is in, such as "Wicklow, Leinster". Null for a region.</param>
/// <param name="HeldBy">The other rep who holds it, or null when it is part of what the chosen rep holds.</param>
/// <param name="Locations">How many locations the chosen rep owns in it.</param>
/// <param name="Parts">A region's counties or a county's towns.</param>
public sealed record HeldAreaDto(
    PlaceKeyDto Place, string Name, string? Within, string? Customer, string? HeldBy, int Locations, HeldAreaDto[] Parts);
public sealed record FollowingRegionDto(int Id, string Name);
public sealed record TransferImpactDto(int Locations, int Kept, HeldAreaDto[] Areas, FollowingRegionDto[] Regions)
{
    /// <summary>The open visits at the locations that go.</summary>
    public MovingVisitsDto Visits { get; init; } = new(0, []);
}
public sealed record TransferFormDto(
    RepDto[] Holders, RepDto[] Reps, RepDto? From, RepDto? To, HeldAreaDto[] Areas, TransferImpactDto? Impact);
public sealed record AgreedTransferDto(int Locations, int[] RegionIds);

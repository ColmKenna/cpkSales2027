namespace Sales.Web.Services;

public sealed record CustomerDto(int Id, string Name);
public sealed record CustomerListDto(CustomerDto[] Items, string? Next);
/// <param name="IsClosed">Whether it is closed for good, and not just for a while.</param>
public sealed record LocationDto(int Id, string Name, TownDto Town, bool IsClosed = false)
{
    /// <summary>Tells it from the customer's other locations, which often share its name.</summary>
    public string FullName => $"{Name}, {Town.Name}, {Town.County}{(IsClosed ? " (closed)" : "")}";
}

/// <param name="PriceTiers">The names of the Price Tiers that all its locations have.</param>
public sealed record CustomerDetailsDto(CustomerDto Customer, string[] PriceTiers, LocationDto[] Locations, int? Next);

/// <param name="Type">Their Contact Type, where the page needs it. Null also means that they have none.</param>
public sealed record ContactDto(int Id, string Name, TypeChoiceDto? Type = null)
{
    /// <summary>What a location shows while its main contact is inactive, to Head Office and to reps alike.</summary>
    public static string DescribeReplacementNeeded(string name) => $"{name} (inactive) — replacement needed";
}

/// <param name="NewMainContact">Who replaced them at the location where they were marked inactive, if anyone.</param>
/// <param name="NeedReplacement">The locations whose main contact they are while inactive.</param>
public sealed record ContactActiveChangeDto(
    ContactDto Contact, ContactDto? NewMainContact, LocationDto[] NeedReplacement)
{
    private const int MaxNamedLocations = 5;

    /// <summary>What changed when they were marked inactive.</summary>
    public string InactiveText
    {
        get
        {
            string text = $"{Contact.Name} is now inactive at every location they are linked to.";
            if (NewMainContact is not null)
                text += $" {NewMainContact.Name} is now the main contact here.";
            if (NeedReplacement.Length == 0)
                return text;

            string places = string.Join("; ", NeedReplacement.Take(MaxNamedLocations).Select(place => place.FullName));
            int more = NeedReplacement.Length - MaxNamedLocations;
            return $"{text} A new main contact is needed at {places}{(more > 0 ? $"; and {more} more" : "")}.";
        }
    }
}

/// <param name="Contacts">The active contacts of the location.</param>
/// <param name="OtherContacts">The customer's active people who are not linked to the location yet.</param>
/// <param name="ContactTypes">The active ones, to choose from.</param>
public sealed record LocationDetailsDto(
    CustomerDto Customer,
    LocationDto Location,
    int? MainContactId,
    ContactDto[] Contacts,
    ContactDto[] InactiveContacts,
    ContactDto[] OtherContacts,
    TypeChoiceDto[] ContactTypes);

/// <summary>A Location Type or Contact Type with the number of locations or contacts that have it.</summary>
public sealed record DirectoryTypeDto(int Id, string Name, bool IsArchived, int UseCount)
{
    public bool IsUsed => UseCount > 0;
}

/// <summary>A Location Type or Contact Type to choose, or one that was chosen before it was archived.</summary>
public sealed record TypeChoiceDto(int Id, string Name, bool IsArchived)
{
    public string Label => IsArchived ? $"{Name} (archived)" : Name;
}

public sealed record NamedChoiceDto(int Id, string Name);

/// <summary>What Head Office chooses about a location. Null means none.</summary>
public sealed record LocationSetupDto(int? TypeId, int[] ProfileIds, int? MasterLocationId);

/// <param name="Masters">The locations that can be the Master Location.</param>
/// <param name="BranchCount">How many locations it is the Master Location of. With any, it cannot have one itself.</param>
public sealed record LocationSetupChoicesDto(
    CustomerDto Customer,
    LocationDto Location,
    LocationSetupDto Saved,
    TypeChoiceDto[] Types,
    NamedChoiceDto[] Profiles,
    LocationDto[] Masters,
    int BranchCount);

/// <summary>A default that applies to a location, with the names of the Location Profiles that ask for it.</summary>
public sealed record ResolvedDefaultDto<T>(T Value, string[] From) where T : struct
{
    public string FromText => From.Length < 2
        ? $"from {string.Concat(From)}"
        : $"from {string.Join(", ", From[..^1])} and {From[^1]}";
}

public sealed record ResolvedThresholdDto(CatalogItemDto Product, ResolvedDefaultDto<decimal> Threshold)
{
    public string ThresholdText => Units.Describe(Threshold.Value, Product.Measure.Unit);
}

/// <summary>A location's setup in words, with the defaults that its Location Profiles settle on together.</summary>
/// <param name="Next">The SKU to continue the thresholds after. Null on the last page.</param>
public sealed record LocationOverviewDto(
    string? Type,
    NamedChoiceDto[] Profiles,
    LocationDto? MasterLocation,
    LocationDto[] Branches,
    ResolvedDefaultDto<int>? VisitEveryWeeks,
    ResolvedDefaultDto<int>? VisitMinutes,
    ResolvedThresholdDto[] Thresholds,
    string? Next)
{
    public string FrequencyText => Describe(VisitEveryWeeks, LocationProfileDto.DescribeFrequency);

    public string DurationText => Describe(VisitMinutes, LocationProfileDto.DescribeDuration);

    private static string Describe(ResolvedDefaultDto<int>? resolved, Func<int?, string> describe) =>
        resolved is null ? describe(null) : $"{describe(resolved.Value)} ({resolved.FromText})";
}

/// <summary>One of the Gap Lists.</summary>
/// <param name="Id">What Sales.Api calls the gap.</param>
/// <param name="Explanation">What the locations on the list miss, and what fixes it.</param>
public sealed record LocationGapDto(string Id, string Title, string Explanation)
{
    public static LocationGapDto InactiveMainContact { get; } = new(
        "InactiveMainContact",
        "Inactive Main Contact",
        "The main contact of these Locations is inactive. Choose who replaces them.");

    public static LocationGapDto NoProfile { get; } = new(
        "NoProfile",
        "No Profile",
        "These Locations have no Location Profile, so they have no visit or low stock defaults.");

    public static LocationGapDto NoRep { get; } = new(
        "NoRep",
        "No Rep",
        "Nobody covers these Locations: neither they nor their Town, County or Region are assigned to a rep.");

    public static LocationGapDto UnconfirmedPosition { get; } = new(
        "UnconfirmedPosition",
        "Unconfirmed Position",
        "No rep has set the position of these Locations on site. Enter it from a map, or leave it for the rep.");

    public static IReadOnlyList<LocationGapDto> All { get; } =
        [InactiveMainContact, NoProfile, NoRep, UnconfirmedPosition];
}

/// <param name="InactiveMainContact">The name of its main contact while they are inactive.</param>
public sealed record LocationWithGapDto(CustomerDto Customer, LocationDto Location, string? InactiveMainContact);

/// <param name="Counts">How many locations have each gap, by its <see cref="LocationGapDto.Id" />.</param>
/// <param name="Next">The location to continue after. Null on the last page.</param>
public sealed record LocationGapPageDto(
    IReadOnlyDictionary<string, int> Counts, LocationWithGapDto[] Items, int? Next);

namespace Sales.Web.Services;

public sealed record CustomerDto(int Id, string Name);
public sealed record CustomerListDto(CustomerDto[] Items, string? Next);
public sealed record LocationDto(int Id, string Name, TownDto Town)
{
    /// <summary>Tells it from the customer's other locations, which often share its name.</summary>
    public string FullName => $"{Name}, {Town.Name}, {Town.County}";
}

public sealed record CustomerDetailsDto(CustomerDto Customer, LocationDto[] Locations, int? Next);

public sealed record ContactDto(int Id, string Name)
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
public sealed record LocationDetailsDto(
    CustomerDto Customer,
    LocationDto Location,
    int? MainContactId,
    ContactDto[] Contacts,
    ContactDto[] InactiveContacts,
    ContactDto[] OtherContacts);

public sealed record LocationTypeDto(int Id, string Name, int LocationCount);

public sealed record NamedChoiceDto(int Id, string Name);

/// <summary>What Head Office chooses about a location. Null means none.</summary>
public sealed record LocationSetupDto(int? TypeId, int[] ProfileIds, int? MasterLocationId);

/// <param name="Masters">The locations that can be the Master Location.</param>
/// <param name="BranchCount">How many locations it is the Master Location of. With any, it cannot have one itself.</param>
public sealed record LocationSetupChoicesDto(
    CustomerDto Customer,
    LocationDto Location,
    LocationSetupDto Saved,
    NamedChoiceDto[] Types,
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

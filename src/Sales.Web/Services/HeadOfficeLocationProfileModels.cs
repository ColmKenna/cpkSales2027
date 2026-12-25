namespace Sales.Web.Services;

/// <summary>A kind of location with its visit defaults. A product's profile is something else.</summary>
/// <param name="VisitEveryWeeks">How many weeks between visits, or null for no default.</param>
/// <param name="VisitMinutes">How long a visit takes, or null for no default.</param>
public sealed record LocationProfileDto(
    int Id, string Name, int? VisitEveryWeeks, int? VisitMinutes, int ThresholdCount, int LocationCount)
{
    public string FrequencyText => DescribeFrequency(VisitEveryWeeks);

    public string DurationText => DescribeDuration(VisitMinutes);

    public string LocationsText => DescribeLocations(LocationCount);

    internal static string DescribeFrequency(int? everyWeeks) => everyWeeks switch
    {
        null => "Not set",
        1 => "Every week",
        _ => $"Every {everyWeeks} weeks"
    };

    internal static string DescribeDuration(int? minutes) => minutes is null ? "Not set" : $"{minutes} minutes";

    internal static string DescribeLocations(int count) => count == 1 ? "1 Location" : $"{count} Locations";
}

/// <param name="Threshold">Null when the profile has none for the product.</param>
/// <param name="Unit">The unit that the threshold was set in.</param>
public sealed record ProductThresholdDto(CatalogItemDto Product, decimal? Threshold, string? Unit)
{
    public string ThresholdText => Threshold is { } level ? Units.Describe(level, Unit!) : "Not set";

    /// <summary>Whether the product is sold by another unit now, so that the threshold does nothing until it is set again.</summary>
    public bool IsOutOfUse => Threshold is not null && Unit != Product.Measure.Unit;
}

/// <param name="Next">The SKU to continue after. Null on the last page.</param>
public sealed record LocationProfileDetailsDto(
    LocationProfileDto Profile, ProductThresholdDto[] Thresholds, string? Next);

public sealed record LocationProfileThresholdDto(LocationProfileDto Profile, ProductThresholdDto Threshold);

/// <summary>What changing a default does.</summary>
/// <param name="Locations">How many Locations have the profile.</param>
/// <param name="Affected">How many of those end up with another default.</param>
public sealed record LocationProfileImpactDto(int Locations, int Affected);

public sealed record LocationProfileNameDto(string Name);
public sealed record VisitDefaultsDto(int? EveryWeeks, int? Minutes);
public sealed record SavedThresholdDto(decimal? Threshold);

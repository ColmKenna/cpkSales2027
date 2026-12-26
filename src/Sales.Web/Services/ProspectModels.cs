namespace Sales.Web.Services;

/// <summary>A business that a rep visited and that is not a customer.</summary>
public sealed record ProspectDto(int Id, string Name, TownDto Town)
{
    /// <summary>Such as "Main Street Pharmacy in Arklow, Wicklow".</summary>
    public string Text => $"{Name} in {Town.Name}, {Town.County}";
}

/// <summary>A prospect in the rep's own list.</summary>
/// <param name="Susceptibility">"High", "Medium" or "Low", or null when the rep was not asked.</param>
/// <param name="ToComplete">What is still missing: "Address", "ContactDetails" or "LocationType".</param>
/// <param name="Outcome">How Head Office closed it as a duplicate, or null while the rep can go on with it.</param>
/// <param name="HasMerged">Whether another Prospect was merged into it.</param>
public sealed record RepProspectDto(
    int Id, string Name, TownDto Town, string? Susceptibility, DateOnly SavedOn, string[] ToComplete,
    ProspectOutcomeDto? Outcome, bool HasMerged)
{
    /// <summary>The day on which an accepted order made it a customer, or null.</summary>
    public DateOnly? CustomerSince { get; init; }

    public string ToCompleteText => ProspectProgressDto.Describe(ToComplete);
}

/// <summary>What a prospect still misses after a change.</summary>
public sealed record ProspectProgressDto(string[] ToComplete)
{
    public string ToCompleteText => Describe(ToComplete);

    /// <summary>Such as "address, contact details, location type".</summary>
    internal static string Describe(string[] toComplete) => string.Join(", ", toComplete.Select(detail => detail switch
    {
        "Address" => "address",
        "ContactDetails" => "contact details",
        "LocationType" => "location type",
        _ => detail
    }));
}

/// <summary>What the rep adds to a prospect after the visit. Each is null until then.</summary>
public sealed record ProspectDetailsDto(string? Address, string? MainContact, int? LocationTypeId);

/// <param name="Susceptibility">"High", "Medium" or "Low".</param>
/// <param name="Notes">Why the rep chose it, or null.</param>
public sealed record ProspectRatingDto(string Susceptibility, string? Notes, DateOnly RatedOn);

/// <summary>All that the rep saved about a prospect.</summary>
/// <param name="Revision">Which version of the details this is.</param>
/// <param name="Ratings">Latest first. Empty when the rep was never asked.</param>
/// <param name="ToComplete">What is still missing, as in <see cref="RepProspectDto" />.</param>
/// <param name="LocationTypes">Those to choose from.</param>
public sealed record ProspectRecordDto(
    int Id, int Revision, string Name, TownDto Town, DateOnly SavedOn, ProspectDetailsDto Details,
    ProspectRatingDto[] Ratings, SavedCompetitorNoteDto[] Sells, string? Notes, ProspectPositionDto? Position,
    string[] ToComplete, TypeChoiceDto[] LocationTypes)
{
    /// <summary>How Head Office closed it as a duplicate. The rep can only read it then.</summary>
    public ProspectOutcomeDto? Outcome { get; init; }

    /// <summary>The day on which an accepted order made it a customer, or null. The rep can then only add what is missing.</summary>
    public DateOnly? CustomerSince { get; init; }

    /// <summary>Where its Calls and Orders are, or null while there were none.</summary>
    public int? LocationId { get; init; }

    /// <summary>What was written about the Prospects that were merged into it.</summary>
    public ProspectVisitDto[] Merged { get; init; } = [];

    public string ToCompleteText => ProspectProgressDto.Describe(ToComplete);
}

/// <summary>The Location at which the rep records Calls and takes Orders for a prospect.</summary>
public sealed record ProspectLocationDto(int LocationId);

/// <summary>What the pages say about an Order that would make a prospect a customer.</summary>
internal static class ProspectOrders
{
    public const string Annotation = "Prospect — accepting converts to customer";
}

public sealed record ProspectPositionDto(PositionDto Position, double AccuracyMetres)
{
    /// <summary>Such as "52.79410, -6.16490, to within about 12 m".</summary>
    public string Text => $"{Position}, to within about {Math.Ceiling(AccuracyMetres)} m";
}

/// <param name="Towns">The towns that the lead's text ends with.</param>
public sealed record ProspectStartDto(LeadDto Lead, TownMatchesDto Towns);

/// <param name="SubmissionId">New for each prospect, so that sending it twice saves it once.</param>
/// <param name="LeadId">The lead that the rep visited, or null when they walked in without one.</param>
/// <param name="Susceptibility">"High", "Medium" or "Low".</param>
/// <param name="SusceptibilityNotes">Why the rep chose it.</param>
/// <param name="Sells">What it sells.</param>
/// <param name="Position">Where the rep's device was in the shop, or null.</param>
public sealed record CreateProspectDto(
    Guid SubmissionId, int? LeadId, string Name, int TownId, string Susceptibility, string? SusceptibilityNotes,
    CompetitorNoteEntryDto[] Sells, string? Notes, ReadPositionDto? Position);

/// <summary>What the rep's device read.</summary>
public sealed record ReadPositionDto(double Latitude, double Longitude, double AccuracyMetres);

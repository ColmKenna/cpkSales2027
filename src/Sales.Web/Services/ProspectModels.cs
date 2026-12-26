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
public sealed record RepProspectDto(
    int Id, string Name, TownDto Town, string? Susceptibility, DateOnly SavedOn, string[] ToComplete)
{
    /// <summary>Such as "address, contact details, location type".</summary>
    public string ToCompleteText => string.Join(", ", ToComplete.Select(detail => detail switch
    {
        "Address" => "address",
        "ContactDetails" => "contact details",
        "LocationType" => "location type",
        _ => detail
    }));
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

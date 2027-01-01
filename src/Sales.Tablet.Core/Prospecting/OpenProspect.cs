using System.Text.Json.Serialization;

namespace Sales.Tablet.Core.Prospecting;

/// <summary>A business that the rep visited and can go on with: it is not a customer, and not closed as a duplicate.</summary>
/// <param name="SubmissionId">The id that it was captured with, on this tablet or elsewhere.</param>
/// <param name="Details">What the rep adds after the visit.</param>
/// <param name="Ratings">What the rep thought of it, latest first. Empty when they were never asked.</param>
/// <param name="Sells">What it sells, in the rep's words.</param>
public sealed record OpenProspect(
    Guid SubmissionId,
    string Name,
    TownDto Town,
    DateOnly SavedOn,
    ProspectDetailsDto Details,
    ProspectRatingDto[] Ratings,
    string[] Sells,
    string? Notes,
    ProspectPositionDto? Position)
{
    /// <summary>Its page in the app.</summary>
    [JsonIgnore] public string Page => $"prospects/{SubmissionId}";

    /// <summary>What is still missing, such as "address, contact details, location type". Null when nothing is.</summary>
    [JsonIgnore]
    public string? ToCompleteText => string.Join(", ", new[]
    {
        Details.Address is null ? "address" : null,
        Details.MainContact is null ? "contact details" : null,
        Details.LocationTypeId is null ? "location type" : null
    }.OfType<string>()) is { Length: > 0 } missing ? missing : null;
}

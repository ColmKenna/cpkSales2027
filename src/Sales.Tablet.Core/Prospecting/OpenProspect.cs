using System.Text.Json.Serialization;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;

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
    /// <summary>
    ///     Whether the server had made a Location for its Calls and Orders at the last Sync. That is among the snapshot's
    ///     unless it went to somebody else.
    /// </summary>
    public bool HasLocation { get; init; }

    /// <summary>What it sells, with what each note is linked to, or only the texts in a day saved by an older app.</summary>
    public SavedNote[] SellingNotes { get => field ?? SavedNote.FromTexts(Sells); init; }

    /// <summary>What was written about the Prospects that were merged into it, oldest first. None in a day saved by an older app.</summary>
    public MergedVisit[] Merged { get; init; } = [];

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

    /// <summary>
    ///     Stands in for the Location that the server makes once it gets a Call or an Order there. Nothing is known about it,
    ///     and it has no Price Tiers and only the offers for everyone, as on the server.
    /// </summary>
    internal SnapshotLocation ToLocation() => new(
        new RepLocationMatchDto(0, Name, "", Town.Name, false, false, null, false) { IsProspect = true },
        Town, null, [], [], [], null, [], null, [], 0, [], [], [], null, null, null)
    {
        Address = Details.Address, ProspectId = SubmissionId
    };
}

/// <summary>What a rep wrote about a Prospect that was merged into another.</summary>
/// <param name="RepName">Null when it is not known.</param>
/// <param name="IsOwn">Whether the signed-in rep wrote it.</param>
/// <param name="Rating">The latest Susceptibility, or null when the rep was not asked.</param>
public sealed record MergedVisit(
    string? RepName,
    bool IsOwn,
    DateOnly SavedOn,
    ProspectRatingDto? Rating,
    SavedNote[] Sells,
    string? Notes,
    ProspectPositionDto? Position)
{
    /// <summary>Such as "Aoife Byrne, 3 Oct 2026".</summary>
    [JsonIgnore]
    public string Text => $"{(IsOwn ? "You" : RepName ?? "Another rep")}, {ProspectOutcomeDto.Format(SavedOn)}";
}

/// <summary>A Prospect that the rep can't go on with any more.</summary>
/// <param name="SettledOn">The day on which it became a customer, or Head Office closed it.</param>
/// <param name="Outcome">How Head Office closed it as a duplicate, or null when it became a customer.</param>
/// <param name="MergedIntoId">The <see cref="OpenProspect.SubmissionId" /> of the rep's own one that goes on, or null.</param>
public sealed record SettledProspect(
    OpenProspect Prospect, DateOnly SettledOn, ProspectOutcomeDto? Outcome, Guid? MergedIntoId)
{
    /// <summary>Whether an accepted Order made it a customer. The rep can then still add what is missing.</summary>
    [JsonIgnore] public bool IsCustomer => Outcome is null;
}

/// <param name="Latest">Latest first.</param>
/// <param name="HasEarlier">Whether the website has more than those.</param>
public sealed record SettledProspects(SettledProspect[] Latest, bool HasEarlier);

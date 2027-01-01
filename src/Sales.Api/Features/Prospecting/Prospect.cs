using System.Text.Json.Serialization;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Prospecting;

/// <summary>Something that a prospect still misses before it can be a customer.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProspectDetail>))]
internal enum ProspectDetail
{
    Address = 1,
    ContactDetails,
    LocationType
}

/// <summary>
///     A business that a rep visited and that is not a customer. It gets a <see cref="Directory.Location" /> when the
///     rep first records a call or takes an order there, and becomes a customer when an order there is accepted.
/// </summary>
internal sealed class Prospect
{
    public int Id { get; init; }

    /// <summary>
    ///     Chosen by whoever submits the prospect, and unique for the rep. Submitting it again, after a lost reply for
    ///     example, finds this prospect instead of saving another.
    /// </summary>
    public required Guid SubmissionId { get; init; }

    /// <summary>The subject id of the rep who visited it. As with <see cref="Lead.RepId" />, there may be no such row.</summary>
    public required string RepId { get; init; }

    /// <summary>
    ///     The lead that the rep visited, which this converted, or null when they walked in without one. A lead becomes
    ///     one prospect.
    /// </summary>
    public required int? LeadId { get; init; }

    public required string Name { get; init; }

    public required int TownId { get; init; }
    public Town Town { get; init; } = null!;

    /// <summary>What the rep wrote about it, or null.</summary>
    public required string? Notes { get; init; }

    /// <summary>What it sells, in the order that the rep wrote it.</summary>
    public ICollection<SellingNote> SellingNotes { get; init; } = [];

    /// <summary>None for a prospect that was saved before reps were asked.</summary>
    public ICollection<SusceptibilityRating> SusceptibilityRatings { get; init; } = [];

    /// <summary>In degrees. The rep's device read it in the shop. All three have a value, or none.</summary>
    public double? Latitude { get; private set; }

    public double? Longitude { get; private set; }

    /// <summary>How far out the device said that it could be.</summary>
    public double? AccuracyMetres { get; private set; }

    /// <summary>Where the shop is, or null when the rep did not say.</summary>
    public PositionReading? Position
    {
        get => this is { Latitude: { } latitude, Longitude: { } longitude, AccuracyMetres: { } metres }
            ? new PositionReading(new GeoPosition(latitude, longitude), metres)
            : null;
        init => (Latitude, Longitude, AccuracyMetres) =
            (value?.Position.Latitude, value?.Position.Longitude, value?.AccuracyMetres);
    }

    public required DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>Where it is in its town, in the rep's words. Like the two below, it is null until the rep adds it.</summary>
    public string? Address { get; set; }

    /// <summary>The name of the person to deal with. They are not a <see cref="Contact" />, because those belong to a customer.</summary>
    public string? MainContact { get; set; }

    public int? LocationTypeId { get; set; }
    public LocationType? LocationType { get; init; }

    /// <summary>Goes up each time that the address, main contact or location type changes.</summary>
    public int Revision { get; set; }

    /// <summary>Where calls and orders are recorded, or null while there were none. A closed prospect keeps the one it had.</summary>
    public int? LocationId { get; set; }

    public Location? Location { get; set; }

    /// <summary>When it became a customer, or null. The order below has a value once this has.</summary>
    public DateTimeOffset? ConvertedAtUtc { get; private set; }

    /// <summary>The accepted order that made it a customer.</summary>
    public int? ConvertedByOrderId { get; private set; }

    /// <summary>
    ///     How Head Office closed it as a duplicate. Null while the rep can go on with it, also when they decided that it
    ///     is <see cref="DuplicateOutcome.New" />.
    /// </summary>
    public DuplicateOutcome? Outcome { get; private set; }

    public DateTimeOffset? ClosedAtUtc { get; private set; }

    /// <summary>The location that it is, when that was kept with its rep or handed over.</summary>
    public int? DuplicateOfId { get; private set; }

    public Location? DuplicateOf { get; init; }

    /// <summary>Who had the location when it was kept with its rep. Null when nobody did.</summary>
    public string? CoveredById { get; private set; }

    public Rep? CoveredBy { get; init; }

    /// <summary>The prospect that goes on with its notes, when it was merged.</summary>
    public int? MergedIntoId { get; private set; }

    public Prospect? MergedInto { get; init; }

    /// <param name="coveredById">Who has the location, when it stays with them.</param>
    public void CloseAsLocation(DuplicateOutcome outcome, int locationId, string? coveredById, DateTimeOffset now) =>
        (Outcome, DuplicateOfId, CoveredById, ClosedAtUtc) = (outcome, locationId, coveredById, now);

    public void Convert(int orderId, DateTimeOffset now) => (ConvertedByOrderId, ConvertedAtUtc) = (orderId, now);

    public void MergeInto(Prospect kept, DateTimeOffset now) =>
        (Outcome, MergedIntoId, ClosedAtUtc) = (DuplicateOutcome.Merged, kept.Id, now);

    /// <summary>Points to the prospect that goes on, after the one that this was merged into was merged itself.</summary>
    public void FollowMerge(int keptId) => MergedIntoId = keptId;

    /// <summary>
    ///     What the rep thought of it, latest first. One that they chose on a tablet can arrive after a later one.
    /// </summary>
    public IEnumerable<SusceptibilityRating> ListRatings() =>
        SusceptibilityRatings.OrderByDescending(rating => rating.RatedAtUtc).ThenByDescending(rating => rating.Id);

    /// <summary>Lists what the rep still has to add. None of it is asked for in the shop.</summary>
    public static IReadOnlyList<ProspectDetail> FindMissing(string? address, string? mainContact, int? locationTypeId)
    {
        List<ProspectDetail> missing = [];
        if (address is null)
            missing.Add(ProspectDetail.Address);
        if (mainContact is null)
            missing.Add(ProspectDetail.ContactDetails);
        if (locationTypeId is null)
            missing.Add(ProspectDetail.LocationType);
        return missing;
    }
}

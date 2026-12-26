using System.Text.Json.Serialization;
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
///     A business that a rep visited and that is not a customer. It is kept apart from the customers'
///     <see cref="Location" />s, so that nothing that counts or lists those has to leave it out.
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

using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A position that a rep took with their device at a location, "Confirmed on site", or that Head Office entered from
///     a map for a location without one. The latest one that nobody took back is where the location is, by when it was taken,
///     and one from a map only counts while there is no other. The earlier ones stay, so that a rep can go back to them.
/// </summary>
internal sealed class LocationPosition
{
    public int Id { get; init; }

    /// <summary>
    ///     Chosen by the tablet that sends the position later, and unique for the rep, so that it is saved once. Null for
    ///     any other.
    /// </summary>
    public Guid? SubmissionId { get; init; }

    public required int LocationId { get; init; }
    public Location Location { get; init; } = null!;
    public required double Latitude { get; init; }
    public required double Longitude { get; init; }

    /// <summary>How far out the device said that it could be. Null when Head Office entered the position.</summary>
    public double? AccuracyMetres { get; init; }

    /// <summary>The rep whose device it was. Null when Head Office entered the position.</summary>
    public string? RepId { get; init; }

    public Rep? Rep { get; init; }

    /// <summary>Who at Head Office entered it. Null when a rep's device read it.</summary>
    public string? EnteredById { get; init; }

    public required DateTimeOffset CapturedAtUtc { get; init; }

    /// <summary>When a rep went back to the position before this one, or null while it stands.</summary>
    public DateTimeOffset? RevertedAtUtc { get; set; }
}

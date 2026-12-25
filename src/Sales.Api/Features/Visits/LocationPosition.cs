using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A position that a rep took with their device at a location. The latest one that nobody took back is where the
///     location is, "Confirmed on site". The earlier ones stay, so that a rep can go back to them.
/// </summary>
internal sealed class LocationPosition
{
    public int Id { get; init; }
    public required int LocationId { get; init; }
    public Location Location { get; init; } = null!;
    public required double Latitude { get; init; }
    public required double Longitude { get; init; }

    /// <summary>How far out the device said that it could be.</summary>
    public required double AccuracyMetres { get; init; }

    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;
    public required DateTimeOffset CapturedAtUtc { get; init; }

    /// <summary>When a rep went back to the position before this one, or null while it stands.</summary>
    public DateTimeOffset? RevertedAtUtc { get; set; }
}

using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>
///     Says that a multi-branch order that a rep built on a tablet has become theirs on the website. It stays when that one
///     is finished or deleted, so that the tablet can send the same order again without starting another.
/// </summary>
internal sealed class BranchOrderHandover
{
    public int Id { get; init; }
    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;

    /// <summary>Made by the tablet.</summary>
    public required Guid SubmissionId { get; init; }

    public required Guid SnapshotId { get; init; }
    public required int MasterLocationId { get; init; }
    public Location MasterLocation { get; init; } = null!;
    public required DateTimeOffset CapturedAtUtc { get; init; }

    /// <summary>What the tablet was told when it arrived.</summary>
    public required CaptureChange[] Changes { get; init; }
}

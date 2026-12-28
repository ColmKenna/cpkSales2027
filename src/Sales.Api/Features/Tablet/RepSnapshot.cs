using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>
///     Says that a rep downloaded their day to a tablet, and when. What they record offline names the snapshot that they
///     had, so that it can be checked against how things were then. The content itself is not kept.
/// </summary>
internal sealed class RepSnapshot
{
    public required Guid Id { get; init; }
    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;

    /// <summary>A moment before anything in it was read, so nothing in it is older.</summary>
    public required DateTimeOffset TakenAtUtc { get; init; }
}

/// <summary>What a tablet needs to show a rep's day without a connection.</summary>
/// <param name="TakenAt">In the reps' local time.</param>
/// <param name="Upcoming">See <see cref="RepHomeStore.ReadUpcomingAsync" />.</param>
/// <param name="Locations">Every location where the rep can work, in the order in which they are listed.</param>
internal sealed record SnapshotContent(
    Guid Id,
    DateTimeOffset TakenAt,
    string RepId,
    string RepName,
    RepDay Today,
    IReadOnlyList<UpcomingVisit> Upcoming,
    IReadOnlyList<CoveredVisit> Covering,
    IReadOnlyList<LeftVisit> Left,
    IReadOnlyList<SnapshotLocation> Locations);

/// <param name="VisitsDue">The visits that it is waiting for now, first deadline first.</param>
internal sealed record SnapshotLocation(
    RepLocationMatch Match, TownSummary Town, RepMainContact? MainContact, IReadOnlyList<VisitDueSummary> VisitsDue);

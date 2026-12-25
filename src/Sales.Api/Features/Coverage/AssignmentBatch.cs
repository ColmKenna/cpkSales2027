namespace Sales.Api.Features.Coverage;

/// <summary>
///     A named reassignment of locations from one rep to another, such as "Paternity cover". Its assignments are the
///     <see cref="TerritoryAssignment" /> rows that refer to it, one for each location, or more when
///     reversing a later batch restored one. Batches are permanent, like the history, and two can have the same name.
/// </summary>
/// <remarks>
///     A location is unchanged since while it has an assignment from the batch that has not ended. Before the batch it either had
///     an assignment of its own, which ended at the very moment that the batch was made, or followed its town, county or
///     region.
/// </remarks>
internal sealed class AssignmentBatch
{
    public int Id { get; init; }
    public required string Name { get; init; }

    /// <summary>Who owned every location in the batch until then.</summary>
    public required string FromRepId { get; init; }

    public Rep FromRep { get; init; } = null!;
    public required string ToRepId { get; init; }
    public Rep ToRep { get; init; } = null!;
    public required DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>The subject id of the manager who made the batch.</summary>
    public required string CreatedById { get; init; }

    public ICollection<TerritoryAssignment> Assignments { get; init; } = [];
    public ICollection<BatchReversal> Reversals { get; init; } = [];
}

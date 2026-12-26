namespace Sales.Api.Features.Coverage;

/// <summary>
///     One time that a manager returned some or all of a batch's locations. Permanent, like the batch. The assignments
///     that it ended and the ones that it restored have its exact moment as their end and their start.
/// </summary>
internal sealed class BatchReversal
{
    public int Id { get; init; }
    public int BatchId { get; init; }
    public AssignmentBatch Batch { get; init; } = null!;
    public required DateTimeOffset ReversedAtUtc { get; init; }

    /// <summary>The subject id of the manager who returned the locations.</summary>
    public required string ReversedById { get; init; }

    /// <summary>How many locations were returned.</summary>
    public required int LocationCount { get; init; }
}

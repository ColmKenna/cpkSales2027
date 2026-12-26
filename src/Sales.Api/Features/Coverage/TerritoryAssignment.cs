using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     One period in which a rep was assigned to a region, county, town or location. Exactly one of the four
///     is set. Rows are the permanent assignment history: a new assignment ends the previous one and adds a
///     row, reversing a batch can end one without a new one, and nothing else ever changes or removes them.
/// </summary>
internal sealed class TerritoryAssignment
{
    public int Id { get; init; }
    public int? RegionId { get; init; }
    public Region? Region { get; init; }
    public int? CountyId { get; init; }
    public County? County { get; init; }
    public int? TownId { get; init; }
    public Town? Town { get; init; }
    public int? LocationId { get; init; }
    public Location? Location { get; init; }
    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;
    public required DateTimeOffset AssignedAtUtc { get; init; }

    /// <summary>The subject id of the manager who made the assignment, of the Head Office user who handed the location over, or of the rep who began to work at their prospect.</summary>
    public required string AssignedById { get; init; }

    /// <summary>When another assignment replaced this one or it was removed, or null while it is current.</summary>
    public DateTimeOffset? EndedAtUtc { get; set; }

    /// <summary>
    ///     The batch that made the assignment, also when reversing a later batch restored it. Null when it was made on its
    ///     own or by a transfer.
    /// </summary>
    public int? BatchId { get; init; }

    public AssignmentBatch? Batch { get; init; }
}

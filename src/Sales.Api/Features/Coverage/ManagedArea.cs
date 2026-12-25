using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     A region or county that a Sales Manager looks after. Exactly one of the two is set. It says which places a manager is
///     shown first, and does not limit where they can assign reps. Several managers can look after the same one.
/// </summary>
internal sealed class ManagedArea
{
    public int Id { get; init; }

    /// <summary>The manager's subject id.</summary>
    public required string ManagerId { get; init; }

    public int? RegionId { get; init; }
    public Region? Region { get; init; }
    public int? CountyId { get; init; }
    public County? County { get; init; }
}

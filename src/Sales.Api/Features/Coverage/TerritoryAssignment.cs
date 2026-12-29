using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Coverage;

/// <summary>
///     One period in which a rep was assigned to a region, county, town or location. Exactly one of the four
///     is set. Rows are the permanent assignment history: a new assignment ends the previous one and adds a
///     row, reversing a batch can end one without a new one, and nothing else ever changes or removes them.
/// </summary>
internal sealed class TerritoryAssignment
{
    internal static TerritoryAssignment Start(
        PlaceKey place, string repId, string assignedById, DateTimeOffset now, int? batchId = null) => new()
    {
        RegionId = place.Level == CoverageLevel.Region ? place.Id : null,
        CountyId = place.Level == CoverageLevel.County ? place.Id : null,
        TownId = place.Level == CoverageLevel.Town ? place.Id : null,
        LocationId = place.Level == CoverageLevel.Location ? place.Id : null,
        RepId = repId,
        AssignedById = assignedById,
        AssignedAtUtc = now,
        BatchId = batchId
    };

    internal static PlaceKey PlaceOf(int? regionId, int? countyId, int? townId, int? locationId) =>
        regionId is { } region ? new PlaceKey(CoverageLevel.Region, region)
        : countyId is { } county ? new PlaceKey(CoverageLevel.County, county)
        : townId is { } town ? new PlaceKey(CoverageLevel.Town, town)
        : new PlaceKey(CoverageLevel.Location, locationId!.Value);

    internal PlaceKey Place() => PlaceOf(RegionId, CountyId, TownId, LocationId);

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

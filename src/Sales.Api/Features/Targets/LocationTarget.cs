using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Targets;

/// <summary>
///     Value and/or unit target set by a Sales Manager for one Location and one period (quarter or month).
///     Blank means no target is set (no row stored), never zero. Chain Roll-up sums a Master Location's branches
///     (never a Customer as a whole).
/// </summary>
internal sealed class LocationTarget : ITarget
{
    public required int LocationId { get; init; }
    public Location Location { get; init; } = null!;
    public required TargetPeriodKind PeriodKind { get; init; }
    public required int Year { get; init; }
    public required int PeriodNumber { get; init; }
    public decimal? ValueTarget { get; set; }
    public decimal? UnitsTarget { get; set; }
    public required DateTimeOffset UpdatedAtUtc { get; set; }
    public required string UpdatedById { get; set; }
}

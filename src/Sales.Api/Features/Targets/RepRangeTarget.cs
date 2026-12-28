using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;

namespace Sales.Api.Features.Targets;

/// <summary>
///     Value and/or unit target set by a Sales Manager for one rep, one ProductRange, and one period.
///     Blank means no target is set (no row stored), never zero.
/// </summary>
internal sealed class RepRangeTarget : ITarget
{
    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;
    public required int RangeId { get; init; }
    public ProductRange Range { get; init; } = null!;
    public required TargetPeriodKind PeriodKind { get; init; }
    public required int Year { get; init; }
    public required int PeriodNumber { get; init; }
    public decimal? ValueTarget { get; set; }
    public decimal? UnitsTarget { get; set; }
    public required DateTimeOffset UpdatedAtUtc { get; set; }
    public required string UpdatedById { get; set; }
}

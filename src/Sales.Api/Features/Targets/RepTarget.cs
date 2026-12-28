using Sales.Api.Features.Coverage;

namespace Sales.Api.Features.Targets;

/// <summary>
///     Value and/or unit target set by a Sales Manager for one rep and one period (quarter or month).
///     Blank means no target is set, so a row exists only when at least one of ValueTarget or UnitsTarget is set.
/// </summary>
internal sealed class RepTarget : ITarget
{
    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;
    public required TargetPeriodKind PeriodKind { get; init; }
    public required int Year { get; init; }
    public required int PeriodNumber { get; init; }
    public decimal? ValueTarget { get; set; }
    public decimal? UnitsTarget { get; set; }
    public required DateTimeOffset UpdatedAtUtc { get; set; }
    public required string UpdatedById { get; set; }
}

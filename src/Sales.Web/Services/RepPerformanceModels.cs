namespace Sales.Web.Services;

public sealed record RepRangePerformanceRowDto(
    int RangeId,
    string RangeName,
    bool IsArchived,
    decimal ActualValue,
    decimal? ValueTarget,
    decimal? ValuePercent,
    decimal ActualUnits,
    decimal? UnitsTarget,
    decimal? UnitsPercent)
{
    public string? ValuePercentText => ValuePercent is { } p ? TargetRules.FormatPercent(p) : null;
    public string? UnitsPercentText => UnitsPercent is { } p ? TargetRules.FormatPercent(p) : null;
}

public sealed record RepLocationPerformanceRowDto(
    int LocationId,
    string LocationName,
    string Town,
    string County,
    string CustomerName,
    bool CanOpen,
    int? MasterLocationId,
    string? MasterLocationName,
    decimal ActualValue,
    decimal? ValueTarget,
    decimal? ValuePercent,
    decimal ActualUnits,
    decimal? UnitsTarget,
    decimal? UnitsPercent,
    int OwnedBranchCount,
    decimal? ChainActualValue,
    decimal? ChainValueTarget,
    decimal? ChainValuePercent)
{
    public string? ValuePercentText => ValuePercent is { } p ? TargetRules.FormatPercent(p) : null;
    public string? UnitsPercentText => UnitsPercent is { } p ? TargetRules.FormatPercent(p) : null;
    public string? ChainValuePercentText => ChainValuePercent is { } p ? TargetRules.FormatPercent(p) : null;
    public bool HasTarget => ValueTarget is not null || UnitsTarget is not null;
}

public sealed record RepPerformanceViewDto(
    TargetPeriodInfoDto Period,
    string TimeLeftText,
    decimal ActualValue,
    decimal? ValueTarget,
    decimal? ValuePercent,
    decimal ActualUnits,
    decimal? UnitsTarget,
    decimal? UnitsPercent,
    decimal UnfulfilledValue,
    int UnfulfilledOrderCount,
    RepRangePerformanceRowDto[] Ranges,
    RepLocationPerformanceRowDto[] Locations)
{
    public string? ValuePercentText => ValuePercent is { } p ? TargetRules.FormatPercent(p) : null;
    public string? UnitsPercentText => UnitsPercent is { } p ? TargetRules.FormatPercent(p) : null;
}

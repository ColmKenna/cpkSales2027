using System.Globalization;

namespace Sales.Web.Services;

public sealed record TargetPeriodInfoDto(
    string Code,
    string Kind,
    int Year,
    int Number,
    string Title,
    DateOnly StartsOn,
    DateOnly EndsOn,
    string? PreviousCode,
    string? PreviousTitle,
    string? NextCode,
    string? NextTitle,
    string AlternateModeCode)
{
    public bool IsQuarter => string.Equals(Kind, nameof(TargetPeriodKind.Quarter), StringComparison.Ordinal);

    public string RangeText => string.Create(
        CultureInfo.InvariantCulture,
        $"{StartsOn:d MMM yyyy} – {EndsOn:d MMM yyyy}");
}

public sealed record RepTargetRowDto(
    string RepId,
    string Name,
    string? Email,
    decimal? ValueTarget,
    decimal? UnitsTarget,
    decimal? PriorValueTarget,
    decimal? PriorUnitsTarget)
{
    public string? PriorSummaryText
    {
        get
        {
            List<string> parts = [];
            if (PriorValueTarget is { } value)
                parts.Add(value.ToString("C"));
            if (PriorUnitsTarget is { } units)
                parts.Add($"{Units.Format(units)} units");
            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
    }
}

public sealed record RepTargetSheetDto(
    TargetPeriodInfoDto Period,
    ScopeAreaDto[] Area,
    bool Everywhere,
    RepTargetRowDto[] Reps,
    bool CanCarryForward,
    int PriorTargetCount,
    int ExistingTargetCount);

public sealed record SaveRepTargetRowDto(string RepId, decimal? ValueTarget, decimal? UnitsTarget);

public sealed record SavedRepTargetsDto(string PeriodCode, int SavedCount, int ClearedCount);

public sealed record CarriedForwardRepTargetsDto(string FromPeriodCode, string FromPeriodTitle, int CopiedCount);

public sealed record TargetRangeOptionDto(
    int Id, string Name, int ProductCount, bool IsArchived, int TargetedRepCount);

public sealed record RepRangeTargetSheetDto(
    TargetPeriodInfoDto Period,
    ScopeAreaDto[] Area,
    bool Everywhere,
    TargetRangeOptionDto[] Ranges,
    TargetRangeOptionDto? SelectedRange,
    RepTargetRowDto[] Reps,
    bool CanCarryForward,
    int PriorTargetCount,
    int ExistingTargetCount);

public sealed record SavedRepRangeTargetsDto(
    int RangeId, string RangeName, string PeriodCode, int SavedCount, int ClearedCount);

using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>Shared input row, validation, and running-total logic for M-12 target entry pages.</summary>
public static class TargetFormRows
{
    public sealed class TargetInputRow
    {
        public string RepId { get; set; } = string.Empty;
        public string? Value { get; set; }
        public string? Units { get; set; }
    }

    public readonly record struct RunningTotals(
        decimal ValueTotal, int RepsWithValue, decimal UnitsTotal, int RepsWithUnits);

    public static List<TargetInputRow> FromReps(RepTargetRowDto[] reps) =>
    [
        .. reps.Select(rep => new TargetInputRow
        {
            RepId = rep.RepId,
            Value = rep.ValueTarget is { } value ? FormatMoneyInput(value) : string.Empty,
            Units = rep.UnitsTarget is { } units ? Units.Format(units) : string.Empty
        })
    ];

    public static (List<SaveRepTargetRowDto> Payload, string? ProblemMessage) ValidateAndBuildPayload(
        IReadOnlyList<TargetInputRow> rows, ModelStateDictionary modelState)
    {
        List<SaveRepTargetRowDto> payload = new(rows.Count);
        HashSet<string> seen = new(StringComparer.Ordinal);
        string? problem = null;

        for (int i = 0; i < rows.Count; i++)
        {
            TargetInputRow row = rows[i];
            if (string.IsNullOrWhiteSpace(row.RepId) || !seen.Add(row.RepId))
            {
                problem = "The target list was invalid. Reload the page and try again.";
                modelState.AddModelError(string.Empty, problem);
                break;
            }

            decimal? valueTarget = null;
            if (!string.IsNullOrWhiteSpace(row.Value))
            {
                if (!TryParseValue(row.Value, out decimal parsedValue) || !TargetRules.IsValidValueTarget(parsedValue))
                    modelState.AddModelError(
                        $"Rows[{i}].Value",
                        $"Enter an amount above zero and up to {TargetRules.MaxValueTarget:N2}, with at most 2 decimal places, or leave blank.");
                else
                    valueTarget = parsedValue;
            }

            decimal? unitsTarget = null;
            if (!string.IsNullOrWhiteSpace(row.Units))
            {
                if (Units.Read(row.Units) is not { } parsedUnits || !TargetRules.IsValidUnitsTarget(parsedUnits))
                    modelState.AddModelError(
                        $"Rows[{i}].Units",
                        $"Enter a quantity above zero and up to {Units.Format(TargetRules.MaxUnitsTarget)}, with at most {Quantities.MaxDecimals} decimal places, or leave blank.");
                else
                    unitsTarget = parsedUnits;
            }

            payload.Add(new SaveRepTargetRowDto(row.RepId, valueTarget, unitsTarget));
        }

        return (payload, problem);
    }

    public static RunningTotals ComputeTotals(IReadOnlyList<TargetInputRow> rows)
    {
        decimal valueTotal = 0m;
        int valueCount = 0;
        decimal unitsTotal = 0m;
        int unitsCount = 0;

        foreach (TargetInputRow row in rows)
        {
            if (!string.IsNullOrWhiteSpace(row.Value) &&
                TryParseValue(row.Value, out decimal v) &&
                TargetRules.IsValidValueTarget(v))
            {
                valueTotal += v;
                valueCount++;
            }

            if (!string.IsNullOrWhiteSpace(row.Units) &&
                Units.Read(row.Units) is { } u &&
                TargetRules.IsValidUnitsTarget(u))
            {
                unitsTotal += u;
                unitsCount++;
            }
        }

        return new RunningTotals(valueTotal, valueCount, unitsTotal, unitsCount);
    }

    public static bool TryParseValue(string? text, out decimal value)
    {
        value = 0m;
        if (!decimal.TryParse(
                text,
                NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out decimal parsed))
            return false;

        if (decimal.Round(parsed, 2) != parsed)
            return false;

        value = parsed;
        return true;
    }

    public static string FormatMoneyInput(decimal value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string DescribeSaved(int savedCount, int clearedCount, string subject)
    {
        string targetWord = savedCount == 1 ? "rep target" : "rep targets";
        if (clearedCount > 0)
        {
            string clearedWord = clearedCount == 1 ? "target" : "targets";
            return $"Saved {savedCount} {targetWord} and cleared {clearedCount} {clearedWord} for {subject}.";
        }

        return $"Saved {savedCount} {targetWord} for {subject}.";
    }
}

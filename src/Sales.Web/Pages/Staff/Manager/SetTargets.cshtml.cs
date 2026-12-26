using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     Set Targets (M-12): single-screen rep period target entry with live running totals (feedback only),
///     strict Blank != Zero semantics, and a carry-forward confirmation option from the prior period.
/// </summary>
public sealed class SetTargetsModel(ManagerClient api) : StaffDataPageModel
{
    public sealed class TargetInputRow
    {
        public string RepId { get; set; } = string.Empty;
        public string? Value { get; set; }
        public string? Units { get; set; }
    }

    [BindProperty(SupportsGet = true)] public string? Period { get; set; }

    [BindProperty(SupportsGet = true)] public bool Everywhere { get; set; }

    [BindProperty] public List<TargetInputRow> Rows { get; set; } = [];

    [BindProperty] public List<string> CarryForwardRepIds { get; set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    public string? ProblemMessage { get; private set; }

    public RepTargetSheetDto Sheet { get; private set; } = null!;

    public decimal RunningValueTotal { get; private set; }

    public int RepsWithValue { get; private set; }

    public decimal RunningUnitsTotal { get; private set; }

    public int RepsWithUnits { get; private set; }

    public bool ConfirmCarryForward { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(Period) && !TargetPeriod.TryParse(Period, out _))
            return NotFound();

        ApiCallResult<RepTargetSheetDto> result = await ReadAccessAsync(
            api.GetRepTargetsAsync(Period, Everywhere, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Sheet = result.Value;
        Rows =
        [
            .. Sheet.Reps.Select(rep => new TargetInputRow
            {
                RepId = rep.RepId,
                Value = rep.ValueTarget is { } value ? FormatMoneyInput(value) : string.Empty,
                Units = rep.UnitsTarget is { } units ? Units.Format(units) : string.Empty
            })
        ];
        ComputeTotalsFromRows();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!TargetPeriod.TryParse(Period, out TargetPeriod period))
            return BadRequest();

        List<SaveRepTargetRowDto> payload = new(Rows.Count);
        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int i = 0; i < Rows.Count; i++)
        {
            TargetInputRow row = Rows[i];
            if (string.IsNullOrWhiteSpace(row.RepId) || !seen.Add(row.RepId))
            {
                ProblemMessage = "The target list was invalid. Reload the page and try again.";
                ModelState.AddModelError(string.Empty, ProblemMessage);
                break;
            }

            decimal? valueTarget = null;
            if (!string.IsNullOrWhiteSpace(row.Value))
            {
                if (!TryParseValue(row.Value, out decimal parsedValue) || !TargetRules.IsValidValueTarget(parsedValue))
                    ModelState.AddModelError(
                        $"Rows[{i}].Value",
                        $"Enter an amount above zero and up to {TargetRules.MaxValueTarget:N2}, with at most 2 decimal places, or leave blank.");
                else
                    valueTarget = parsedValue;
            }

            decimal? unitsTarget = null;
            if (!string.IsNullOrWhiteSpace(row.Units))
            {
                if (Units.Read(row.Units) is not { } parsedUnits || !TargetRules.IsValidUnitsTarget(parsedUnits))
                    ModelState.AddModelError(
                        $"Rows[{i}].Units",
                        $"Enter a quantity above zero and up to {Units.Format(TargetRules.MaxUnitsTarget)}, with at most {Quantities.MaxDecimals} decimal places, or leave blank.");
                else
                    unitsTarget = parsedUnits;
            }

            payload.Add(new SaveRepTargetRowDto(row.RepId, valueTarget, unitsTarget));
        }

        if (!ModelState.IsValid)
        {
            ApiCallResult<RepTargetSheetDto> reload = await ReadAccessAsync(
                api.GetRepTargetsAsync(period.Code, Everywhere, cancellationToken));
            if (reload.Value is null)
                return StaffAccessFilter.Failure(reload.StatusCode);

            Sheet = reload.Value;
            ComputeTotalsFromRows();
            return Page();
        }

        ApiCallResult<SavedRepTargetsDto> saved = await ReadAccessAsync(
            api.SaveRepTargetsAsync(period.Code, payload, cancellationToken));
        if (saved.Value is null)
            return StaffAccessFilter.Failure(saved.StatusCode);

        StatusMessage = DescribeSaved(saved.Value, period.Title);
        return RedirectToPage(new { period = period.Code, everywhere = Everywhere ? true : (bool?)null });
    }

    public async Task<IActionResult> OnPostCarryForwardAsync(CancellationToken cancellationToken)
    {
        if (!TargetPeriod.TryParse(Period, out TargetPeriod period))
            return BadRequest();

        ApiCallResult<CarriedForwardRepTargetsDto> result = await ReadAccessAsync(
            api.CarryForwardRepTargetsAsync(period.Code, CarryForwardRepIds, Everywhere, cancellationToken));
        if (result.Value is { } copied)
        {
            string repWord = copied.CopiedCount == 1 ? "rep" : "reps";
            StatusMessage = $"Carried forward targets for {copied.CopiedCount} {repWord} from {copied.FromPeriodTitle} to {period.Title}.";
            return RedirectToPage(new { period = period.Code, everywhere = Everywhere ? true : (bool?)null });
        }

        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ApiCallResult<RepTargetSheetDto> reload = await ReadAccessAsync(
                api.GetRepTargetsAsync(period.Code, Everywhere, cancellationToken));
            if (reload.Value is null)
                return StaffAccessFilter.Failure(reload.StatusCode);

            Sheet = reload.Value;
            Rows =
            [
                .. Sheet.Reps.Select(rep => new TargetInputRow
                {
                    RepId = rep.RepId,
                    Value = rep.ValueTarget is { } value ? FormatMoneyInput(value) : string.Empty,
                    Units = rep.UnitsTarget is { } units ? Units.Format(units) : string.Empty
                })
            ];
            ComputeTotalsFromRows();
            ConfirmCarryForward = true;
            ProblemMessage = "No targets were found in the previous period to carry forward.";
            return Page();
        }

        return StaffAccessFilter.Failure(result.StatusCode);
    }

    private void ComputeTotalsFromRows()
    {
        decimal valueTotal = 0m;
        int valueCount = 0;
        decimal unitsTotal = 0m;
        int unitsCount = 0;

        foreach (TargetInputRow row in Rows)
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

        RunningValueTotal = valueTotal;
        RepsWithValue = valueCount;
        RunningUnitsTotal = unitsTotal;
        RepsWithUnits = unitsCount;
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

    private static string DescribeSaved(SavedRepTargetsDto saved, string periodTitle)
    {
        string targetWord = saved.SavedCount == 1 ? "rep target" : "rep targets";
        if (saved.ClearedCount > 0)
        {
            string clearedWord = saved.ClearedCount == 1 ? "target" : "targets";
            return $"Saved {saved.SavedCount} {targetWord} and cleared {saved.ClearedCount} {clearedWord} for {periodTitle}.";
        }

        return $"Saved {saved.SavedCount} {targetWord} for {periodTitle}.";
    }
}

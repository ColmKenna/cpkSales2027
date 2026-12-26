using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     Set Targets (M-12) for a ProductRange: set Rep–Range Targets per Range and period with strict
///     Blank != Zero semantics, live running totals, and carry-forward from the prior period.
/// </summary>
public sealed class SetRangeTargetsModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int? RangeId { get; set; }

    [BindProperty(SupportsGet = true)] public string? Period { get; set; }

    [BindProperty(SupportsGet = true)] public bool Everywhere { get; set; }

    [BindProperty] public List<TargetFormRows.TargetInputRow> Rows { get; set; } = [];

    [BindProperty] public List<string> CarryForwardRepIds { get; set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    public string? ProblemMessage { get; private set; }

    public RepRangeTargetSheetDto Sheet { get; private set; } = null!;

    public TargetFormRows.RunningTotals Totals { get; private set; }

    public bool ConfirmCarryForward { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(Period) && !TargetPeriod.TryParse(Period, out _))
            return NotFound();

        ApiCallResult<RepRangeTargetSheetDto> result = await ReadAccessAsync(
            api.GetRepRangeTargetsAsync(RangeId, Period, Everywhere, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Sheet = result.Value;
        Rows = TargetFormRows.FromReps(Sheet.Reps);
        Totals = TargetFormRows.ComputeTotals(Rows);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (RangeId is not { } rangeId || !TargetPeriod.TryParse(Period, out TargetPeriod period))
            return BadRequest();

        (List<SaveRepTargetRowDto> payload, string? problem) =
            TargetFormRows.ValidateAndBuildPayload(Rows, ModelState);
        ProblemMessage = problem;

        if (!ModelState.IsValid)
            return await ReloadAsync(rangeId, period.Code, keepPostedRows: true, cancellationToken);

        ApiCallResult<SavedRepRangeTargetsDto> saved = await ReadAccessAsync(
            api.SaveRepRangeTargetsAsync(rangeId, period.Code, payload, cancellationToken));
        if (saved.Value is { } result)
        {
            StatusMessage = TargetFormRows.DescribeSaved(
                result.SavedCount, result.ClearedCount, $"{result.RangeName} ({period.Title})");
            return RedirectToPage(new
            {
                rangeId,
                period = period.Code,
                everywhere = Everywhere ? true : (bool?)null
            });
        }

        if (saved.StatusCode == HttpStatusCode.Conflict)
        {
            ProblemMessage = "This Range is archived, so its targets cannot be edited.";
            return await ReloadAsync(rangeId, period.Code, keepPostedRows: false, cancellationToken);
        }

        return StaffAccessFilter.Failure(saved.StatusCode);
    }

    public async Task<IActionResult> OnPostCarryForwardAsync(CancellationToken cancellationToken)
    {
        if (RangeId is not { } rangeId || !TargetPeriod.TryParse(Period, out TargetPeriod period))
            return BadRequest();

        ApiCallResult<CarriedForwardRepTargetsDto> result = await ReadAccessAsync(
            api.CarryForwardRepRangeTargetsAsync(rangeId, period.Code, CarryForwardRepIds, Everywhere, cancellationToken));
        if (result.Value is { } copied)
        {
            string repWord = copied.CopiedCount == 1 ? "rep" : "reps";
            StatusMessage = $"Carried forward Range targets for {copied.CopiedCount} {repWord} from {copied.FromPeriodTitle} to {period.Title}.";
            return RedirectToPage(new
            {
                rangeId,
                period = period.Code,
                everywhere = Everywhere ? true : (bool?)null
            });
        }

        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ConfirmCarryForward = true;
            ProblemMessage = "Could not carry forward targets for this Range. It may be archived or have no targets in the previous period.";
            return await ReloadAsync(rangeId, period.Code, keepPostedRows: false, cancellationToken);
        }

        return StaffAccessFilter.Failure(result.StatusCode);
    }

    private async Task<IActionResult> ReloadAsync(
        int rangeId, string periodCode, bool keepPostedRows, CancellationToken cancellationToken)
    {
        ApiCallResult<RepRangeTargetSheetDto> reload = await ReadAccessAsync(
            api.GetRepRangeTargetsAsync(rangeId, periodCode, Everywhere, cancellationToken));
        if (reload.Value is null)
            return StaffAccessFilter.Failure(reload.StatusCode);

        Sheet = reload.Value;
        if (!keepPostedRows)
            Rows = TargetFormRows.FromReps(Sheet.Reps);
        Totals = TargetFormRows.ComputeTotals(Rows);
        return Page();
    }
}

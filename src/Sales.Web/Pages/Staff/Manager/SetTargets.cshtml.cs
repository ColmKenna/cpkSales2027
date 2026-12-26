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
    [BindProperty(SupportsGet = true)] public string? Period { get; set; }

    [BindProperty(SupportsGet = true)] public bool Everywhere { get; set; }

    [BindProperty] public List<TargetFormRows.TargetInputRow> Rows { get; set; } = [];

    [BindProperty] public List<string> CarryForwardRepIds { get; set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    public string? ProblemMessage { get; private set; }

    public RepTargetSheetDto Sheet { get; private set; } = null!;

    public TargetFormRows.RunningTotals Totals { get; private set; }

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
        Rows = TargetFormRows.FromReps(Sheet.Reps);
        Totals = TargetFormRows.ComputeTotals(Rows);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!TargetPeriod.TryParse(Period, out TargetPeriod period))
            return BadRequest();

        (List<SaveRepTargetRowDto> payload, string? problem) =
            TargetFormRows.ValidateAndBuildPayload(Rows, ModelState);
        ProblemMessage = problem;

        if (!ModelState.IsValid)
        {
            ApiCallResult<RepTargetSheetDto> reload = await ReadAccessAsync(
                api.GetRepTargetsAsync(period.Code, Everywhere, cancellationToken));
            if (reload.Value is null)
                return StaffAccessFilter.Failure(reload.StatusCode);

            Sheet = reload.Value;
            Totals = TargetFormRows.ComputeTotals(Rows);
            return Page();
        }

        ApiCallResult<SavedRepTargetsDto> saved = await ReadAccessAsync(
            api.SaveRepTargetsAsync(period.Code, payload, cancellationToken));
        if (saved.Value is null)
            return StaffAccessFilter.Failure(saved.StatusCode);

        StatusMessage = TargetFormRows.DescribeSaved(saved.Value.SavedCount, saved.Value.ClearedCount, period.Title);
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
            Rows = TargetFormRows.FromReps(Sheet.Reps);
            Totals = TargetFormRows.ComputeTotals(Rows);
            ConfirmCarryForward = true;
            ProblemMessage = "No targets were found in the previous period to carry forward.";
            return Page();
        }

        return StaffAccessFilter.Failure(result.StatusCode);
    }
}

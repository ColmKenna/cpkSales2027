using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     Set Targets (M-12) for one Location or Master Location chain, showing automatic Chain Roll-up of branches
///     without Customer-level aggregation.
/// </summary>
public sealed class LocationTargetDetailsModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int LocationId { get; set; }

    [BindProperty(SupportsGet = true)] public string? Period { get; set; }

    [BindProperty(SupportsGet = true)] public bool Everywhere { get; set; }

    [BindProperty] public List<TargetFormRows.LocationTargetInputRow> Rows { get; set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    public string? ProblemMessage { get; private set; }

    public LocationTargetDetailsDto Details { get; private set; } = null!;

    public TargetFormRows.ChainRunningTotals ChainTotals { get; private set; }

    public bool ConfirmCarryForward { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(Period) && !TargetPeriod.TryParse(Period, out _))
            return NotFound();

        ApiCallResult<LocationTargetDetailsDto> result = await ReadAccessAsync(
            api.GetLocationTargetDetailsAsync(LocationId, Period, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Details = result.Value;
        Rows = TargetFormRows.FromLocationDetails(Details);
        ChainTotals = TargetFormRows.ComputeChainTotals(Rows);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!TargetPeriod.TryParse(Period, out TargetPeriod period))
            return BadRequest();

        (List<SaveLocationTargetRowDto> payload, string? problem) =
            TargetFormRows.ValidateAndBuildLocationPayload(Rows, ModelState);
        ProblemMessage = problem;

        if (!ModelState.IsValid)
            return await ReloadAsync(period.Code, keepPostedRows: true, cancellationToken);

        ApiCallResult<SavedLocationTargetsDto> saved = await ReadAccessAsync(
            api.SaveLocationTargetsAsync(LocationId, period.Code, payload, cancellationToken));
        if (saved.Value is { } result)
        {
            StatusMessage = TargetFormRows.DescribeSaved(
                result.SavedCount, result.ClearedCount, $"{result.LocationName} ({period.Title})");
            return RedirectToPage(new
            {
                locationId = LocationId,
                period = period.Code,
                everywhere = Everywhere ? true : (bool?)null
            });
        }

        if (saved.StatusCode == HttpStatusCode.Conflict)
        {
            ProblemMessage = "This Location is closed for good, so its targets cannot be edited.";
            return await ReloadAsync(period.Code, keepPostedRows: false, cancellationToken);
        }

        return StaffAccessFilter.Failure(saved.StatusCode);
    }

    public async Task<IActionResult> OnPostCarryForwardAsync(CancellationToken cancellationToken)
    {
        if (!TargetPeriod.TryParse(Period, out TargetPeriod period))
            return BadRequest();

        ApiCallResult<CarriedForwardRepTargetsDto> result = await ReadAccessAsync(
            api.CarryForwardLocationTargetsAsync(LocationId, period.Code, cancellationToken));
        if (result.Value is { } copied)
        {
            string word = copied.CopiedCount == 1 ? "Location target" : "Location targets";
            StatusMessage = $"Carried forward {copied.CopiedCount} {word} from {copied.FromPeriodTitle} to {period.Title}.";
            return RedirectToPage(new
            {
                locationId = LocationId,
                period = period.Code,
                everywhere = Everywhere ? true : (bool?)null
            });
        }

        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ConfirmCarryForward = true;
            ProblemMessage = "Could not carry forward targets. This Location may be closed or have no targets in the previous period.";
            return await ReloadAsync(period.Code, keepPostedRows: false, cancellationToken);
        }

        return StaffAccessFilter.Failure(result.StatusCode);
    }

    private async Task<IActionResult> ReloadAsync(
        string periodCode, bool keepPostedRows, CancellationToken cancellationToken)
    {
        ApiCallResult<LocationTargetDetailsDto> reload = await ReadAccessAsync(
            api.GetLocationTargetDetailsAsync(LocationId, periodCode, cancellationToken));
        if (reload.Value is null)
            return StaffAccessFilter.Failure(reload.StatusCode);

        Details = reload.Value;
        if (!keepPostedRows)
            Rows = TargetFormRows.FromLocationDetails(Details);
        ChainTotals = TargetFormRows.ComputeChainTotals(Rows);
        return Page();
    }
}

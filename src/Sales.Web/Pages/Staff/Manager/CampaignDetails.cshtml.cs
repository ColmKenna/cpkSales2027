using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     How far one Visit Campaign is, and the ways to change it: a later due date for every open visit, and cancelling
///     some of them. Nothing changes until the manager confirms.
/// </summary>
[RequestFormLimits(ValueCountLimit = CampaignRules.MaxLocations + 100)]
public sealed class CampaignDetailsModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int Id { get; set; }

    /// <summary>The new due date.</summary>
    [BindProperty] public DateOnly? EndsOn { get; set; }

    /// <summary>The visits that the manager ticked.</summary>
    [BindProperty] public int[] VisitIds { get; set; } = [];

    /// <summary>What the last change did. The page that creates a campaign sets it too.</summary>
    [TempData] public string? StatusMessage { get; set; }

    /// <summary>Why nothing was saved, when the campaign is not as the manager saw it.</summary>
    public string? ChangedMessage { get; private set; }

    /// <summary>What is wrong with the new due date.</summary>
    public string? ExtendProblem { get; private set; }

    /// <summary>Why no visits can be cancelled.</summary>
    public string? CancelProblem { get; private set; }

    /// <summary>The due date to confirm, or null.</summary>
    public DateOnly? NewEndsOn { get; private set; }

    /// <summary>The visits to confirm the cancelling of. Empty when that is not asked.</summary>
    public CampaignVisitDto[] ToCancel { get; private set; } = [];

    public CampaignDetailsDto Details { get; private set; } = null!;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    /// <summary>Asks to confirm a later due date.</summary>
    public async Task<IActionResult> OnPostPreviewExtendAsync(CancellationToken cancellationToken)
    {
        // The form shows its own message, so a day that could not be read counts as missing.
        ModelState.Clear();
        IActionResult page = await LoadAsync(cancellationToken);
        if (page is not PageResult || Details.OpenCount == 0)
            return page;

        ExtendProblem = FindExtendProblem();
        NewEndsOn = ExtendProblem is null ? EndsOn : null;
        return page;
    }

    /// <param name="seen">The due date that the manager saw.</param>
    public async Task<IActionResult> OnPostExtendAsync(DateOnly? seen, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || seen is not { } current || EndsOn is not { } endsOn)
            return BadRequest();

        ApiCallResult<ExtendedVisitsDto> result =
            await ReadAccessAsync(api.ExtendCampaignAsync(Id, current, endsOn, cancellationToken));
        if (result.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest)
        {
            IActionResult page = await LoadAsync(cancellationToken);
            if (page is PageResult)
                ChangedMessage = "Nothing was saved, because this campaign has changed. This is how it is now.";
            return page;
        }

        if (result.Value is not { } extended)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Extended the due date to {VisitDueDto.Format(endsOn)} for " +
            $"{AbsenceVisitsModel.CountOpenVisits(extended.Count)}. The reps can see it now.";
        return RedirectToPage(new { Id });
    }

    /// <summary>Asks to confirm that the ticked visits should be cancelled.</summary>
    public async Task<IActionResult> OnPostPreviewCancelAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        IActionResult page = await LoadAsync(cancellationToken);
        if (page is not PageResult)
            return page;

        ToCancel = [.. Details.Visits.Where(visit => visit.IsOpen && VisitIds.Contains(visit.Id))];
        if (ToCancel.Length == 0)
            CancelProblem = VisitIds.Length == 0
                ? "Tick at least one visit."
                : "These visits are not open any more, so there is nothing to cancel.";
        return page;
    }

    public async Task<IActionResult> OnPostCancelAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || VisitIds.Length == 0)
            return BadRequest();

        ApiCallResult<CancelledVisitsDto> result =
            await ReadAccessAsync(api.CancelCampaignVisitsAsync(Id, VisitIds, cancellationToken));
        if (result.Value is not { } cancelled)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = (cancelled.Count == 0
                ? "Nothing was cancelled."
                : $"Cancelled {AbsenceVisitsModel.CountVisits(cancelled.Count)}. The reps don't have to make " +
                $"{(cancelled.Count == 1 ? "it" : "them")} any more.") +
            (cancelled.Skipped == 0
                ? ""
                : $" {AbsenceVisitsModel.CountVisits(cancelled.Skipped)} left unchanged, because " +
                $"{(cancelled.Skipped == 1 ? "it was" : "they were")} not open any more.");
        return RedirectToPage(new { Id });
    }

    private string? FindExtendProblem() => EndsOn is { } endsOn
        ? CampaignRules.FindExtensionProblem(endsOn, Details.Campaign.EndsOn, Details.Today)
        : "Enter the new due date.";

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<CampaignDetailsDto> result = await ReadAccessAsync(api.GetCampaignAsync(Id, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Details = result.Value;
        return Page();
    }
}

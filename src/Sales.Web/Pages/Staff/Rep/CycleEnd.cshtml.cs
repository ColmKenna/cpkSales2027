using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What the rep chose for a visit in the digest.</summary>
public sealed class CycleEndChoice
{
    public int VisitId { get; set; }

    /// <summary>KeepOverdue, Missed, or null while they have not chosen.</summary>
    public string? Decision { get; set; }

    public string? Reason { get; set; }
}

/// <summary>A visit in the digest as the page describes it.</summary>
public sealed record EndedVisitRow(EndedVisitDto Visit, DateOnly Today);

/// <summary>
///     The weekly Cycle End Digest: the visits that the signed-in rep did not make in time. They keep each overdue or mark
///     it as missed.
/// </summary>
public sealed class CycleEndModel(RepClient api) : StaffDataPageModel
{
    /// <summary>How many visits the form asks about at once. The rest follow when these are decided.</summary>
    public const int MaxShown = 100;

    [BindProperty] public List<CycleEndChoice> Choices { get; set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    /// <summary>Why nothing was saved.</summary>
    public string? Problem { get; private set; }

    public CycleEndDigestDto Digest { get; private set; } = null!;

    /// <summary>The visits that the form asks about, with those of this week first.</summary>
    public IReadOnlyList<EndedVisitDto> Shown { get; private set; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    /// <summary>Saves what the rep chose. Visits without a choice stay in the digest.</summary>
    public Task<IActionResult> OnPostAsync(CancellationToken cancellationToken) =>
        SettleAsync(Choices.Where(choice => choice.Decision is not null), onlyWaiting: true, cancellationToken);

    /// <summary>Gives every visit in the form the same decision. A reason that the rep entered for one is kept.</summary>
    public Task<IActionResult> OnPostAllAsync(string? all, CancellationToken cancellationToken)
    {
        foreach (CycleEndChoice choice in Choices)
            choice.Decision = all;
        return IsDecision(all) && Choices.Count > 0
            ? SettleAsync(Choices, onlyWaiting: true, cancellationToken)
            : Task.FromResult<IActionResult>(BadRequest());
    }

    /// <summary>Replaces what the rep decided about one visit.</summary>
    public Task<IActionResult> OnPostChangeAsync(
        int visitId, string? decision, string? reason, CancellationToken cancellationToken) =>
        SettleAsync(
            [new CycleEndChoice { VisitId = visitId, Decision = decision, Reason = reason }],
            onlyWaiting: false,
            cancellationToken);

    /// <summary>What the rep chose for a visit before the page was shown again, or null.</summary>
    public CycleEndChoice? ChoiceFor(int visitId) => Choices.Find(choice => choice.VisitId == visitId);

    /// <summary>Such as "1 visit" or "6 visits".</summary>
    public static string CountVisits(int count) => count == 1 ? "1 visit" : $"{count} visits";

    private static bool IsDecision(string? decision) => decision is "KeepOverdue" or "Missed";

    private async Task<IActionResult> SettleAsync(
        IEnumerable<CycleEndChoice> choices, bool onlyWaiting, CancellationToken cancellationToken)
    {
        // The form shows its own message.
        ModelState.Clear();
        VisitSettlementDto[] visits =
        [
            .. choices.Select(choice => new VisitSettlementDto(
                choice.VisitId, choice.Decision ?? "", choice.Decision == "Missed" ? choice.Reason?.Trim() : null))
        ];
        if (!Array.TrueForAll(visits, visit => IsDecision(visit.Decision)) ||
            visits.DistinctBy(visit => visit.VisitId).Count() != visits.Length)
            return BadRequest();
        if (visits.Length == 0)
            return await ExplainAsync("Choose what happens to at least one visit.", cancellationToken);
        if (Array.Exists(visits, visit => visit.Reason?.Length > CycleEndRules.MaxReasonLength))
            return await ExplainAsync(
                $"Nothing was saved. A reason can have at most {CycleEndRules.MaxReasonLength} characters.", cancellationToken);

        ApiCallResult<SettledVisitsDto> result =
            await ReadAccessAsync(api.SettleVisitsAsync(visits, onlyWaiting, cancellationToken));
        if (result.Value is not { } settled)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = (settled.Count > 0 ? $"Saved for {CountVisits(settled.Count)}." : "Nothing was saved.") +
            (settled.Skipped > 0
                ? $" {CountVisits(settled.Skipped)} left unchanged, because something else happened to {(settled.Skipped == 1 ? "it" : "them")} while you had this page open."
                : "");
        return RedirectToPage();
    }

    private async Task<IActionResult> ExplainAsync(string problem, CancellationToken cancellationToken)
    {
        IActionResult page = await LoadAsync(cancellationToken);
        if (page is PageResult)
            Problem = problem;
        return page;
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<CycleEndDigestDto> result = await ReadAccessAsync(api.GetCycleEndDigestAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Digest = result.Value;
        Shown = [.. Digest.New.Concat(Digest.StillOpen).Take(MaxShown)];
        return Page();
    }
}

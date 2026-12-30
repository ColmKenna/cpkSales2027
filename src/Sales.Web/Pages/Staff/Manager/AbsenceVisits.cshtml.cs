using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>The visits that a rep's absence affects, with what a manager decides about each or about all of them.</summary>
public sealed class AbsenceVisitsModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>The absence.</summary>
    [BindProperty(SupportsGet = true)] public int Id { get; set; }

    /// <summary>The visits that the form is about: one, or all that the page showed.</summary>
    [BindProperty] public int[] VisitIds { get; set; } = [];

    /// <summary>Extend, Keep or Cover.</summary>
    [BindProperty] public string? Decision { get; set; }

    [BindProperty] public DateOnly? ExtendTo { get; set; }

    [BindProperty] public string? CoveringRepId { get; set; }

    /// <summary>Why the decision was not saved.</summary>
    public string? Problem { get; private set; }

    /// <summary>The visit that <see cref="Problem" /> is about, or null when it is about all of them.</summary>
    public int? ProblemVisitId { get; private set; }

    public string? ProblemField => Decision switch
    {
        "Extend" when ProblemVisitId is not null => nameof(ExtendTo),
        "Cover" => nameof(CoveringRepId),
        "Extend" or "Keep" => null,
        _ => nameof(Decision)
    };

    /// <summary>Why nothing was saved, when the absence is not the one that the manager saw.</summary>
    public string? ChangedMessage { get; private set; }

    public AbsenceVisitPageDto Data { get; private set; } = null!;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    /// <summary>Decides about one visit.</summary>
    public Task<IActionResult> OnPostAsync(
        DateOnly? seenStart, DateOnly? seenEnd, CancellationToken cancellationToken) =>
        VisitIds.Length == 1
            ? DecideAsync(seenStart, seenEnd, VisitIds[0], onlyUndecided: false, cancellationToken)
            : Task.FromResult<IActionResult>(BadRequest());

    /// <summary>Decides about all visits, each with its own suggested due date when they are extended.</summary>
    /// <param name="includeDecided">Whether to replace the decisions that were already made.</param>
    public Task<IActionResult> OnPostAllAsync(
        DateOnly? seenStart, DateOnly? seenEnd, bool includeDecided, CancellationToken cancellationToken) =>
        DecideAsync(seenStart, seenEnd, visitId: null, !includeDecided, cancellationToken);

    /// <summary>Such as "1 visit" or "6 visits".</summary>
    public static string CountVisits(int count) => count == 1 ? "1 visit" : $"{count} visits";

    /// <summary>Such as "1 open visit" or "6 open visits".</summary>
    public static string CountOpenVisits(int count) => count == 1 ? "1 open visit" : $"{count} open visits";

    private async Task<IActionResult> DecideAsync(
        DateOnly? seenStart, DateOnly? seenEnd, int? visitId, bool onlyUndecided, CancellationToken cancellationToken)
    {
        if (VisitIds.Length == 0 || seenStart is not { } start || seenEnd is not { } end)
            return BadRequest();

        if (FindMissing(visitId) is { } missing)
            return await ExplainAsync(visitId, _ => missing, cancellationToken);

        DateOnly? extendTo = Decision == "Extend" && visitId is not null ? ExtendTo : null;
        ApiCallResult<DecidedVisitsDto> result = await ReadAccessAsync(api.DecideAbsenceVisitsAsync(
            Id,
            new AbsentDaysDto(start, end, null),
            VisitIds,
            Decision!,
            extendTo,
            Decision == "Cover" ? CoveringRepId : null,
            onlyUndecided,
            cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ChangedMessage = "This absence was changed while you had this page open, so nothing was saved. " +
                "This is what is recorded now.";
            return await LoadAsync(cancellationToken);
        }

        if (result.StatusCode == HttpStatusCode.BadRequest)
            return await ExplainAsync(
                visitId,
                data => (extendTo is { } date && data.Absence.Visits.FirstOrDefault(v => v.Id == visitId) is { } visit
                    ? AbsenceRules.FindExtensionProblem(date, visit.EndsOn, end, data.Absence.Today)
                    : Decision == "Cover" ? FindCoverProblem(data, visitId, onlyUndecided)
                    : null) ?? "This could not be saved. Check it and try again.",
                cancellationToken);
        if (result.Value is not { } decided)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = Describe(decided);
        return RedirectToPage(new { Id });
    }

    /// <summary>Asks for what the decision still needs, or returns null when it has everything.</summary>
    private string? FindMissing(int? visitId) => Decision switch
    {
        "Extend" when visitId is not null && ExtendTo is null => "Enter the new due date.",
        "Cover" when string.IsNullOrEmpty(CoveringRepId) => "Choose who covers.",
        "Extend" or "Keep" or "Cover" => null,
        _ => "Choose what happens."
    };

    private string Describe(DecidedVisitsDto decided) => decided.Count == 0
        ? "Nothing was saved, because these visits don't need a decision any more."
        : $"Saved for {CountVisits(decided.Count)}: " + Decision switch
        {
            "Extend" => "a later due date.",
            "Cover" => "another rep covers, and can see it now.",
            _ => "the due date stays."
        } + (decided.Skipped > 0 ? $" {CountVisits(decided.Skipped)} left unchanged." : "");

    /// <summary>Says why the chosen rep can't cover, or null when nothing on the page explains it.</summary>
    private string? FindCoverProblem(AbsenceVisitPageDto data, int? visitId, bool onlyUndecided)
    {
        if (Array.Find(data.Reps, rep => rep.Id == CoveringRepId) is not { } rep)
            return "Choose another rep to cover.";

        foreach (AffectedVisitDto visit in data.Absence.Visits.Where(v =>
                     visitId is null ? !onlyUndecided || v.NeedsDecision : v.Id == visitId))
            if (AbsenceRules.FindCoverProblem(
                    visit.StartsOn,
                    visit.EndsOn,
                    data.Absence.Days.EndsOn,
                    data.Absence.Today,
                    rep.DaysOff.Select(days => (days.StartsOn, days.EndsOn))) is { } problem)
                return visitId is null ? $"Nothing was saved. {visit.Location.FullName}: {problem}" : problem;
        return null;
    }

    /// <param name="describe">Says what was wrong, once the page is loaded.</param>
    private async Task<IActionResult> ExplainAsync(
        int? visitId, Func<AbsenceVisitPageDto, string> describe, CancellationToken cancellationToken)
    {
        IActionResult page = await LoadAsync(cancellationToken);
        if (page is PageResult)
            (Problem, ProblemVisitId) = (describe(Data), visitId);
        return page;
    }

    private protected override async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<AbsenceVisitPageDto> result =
            await ReadAccessAsync(api.GetAbsenceVisitsAsync(Id, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Data = result.Value;
        return Page();
    }
}

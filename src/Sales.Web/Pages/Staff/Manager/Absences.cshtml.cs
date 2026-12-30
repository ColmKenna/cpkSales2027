using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>When reps are off, now or later, with a form to record another absence.</summary>
public sealed class AbsencesModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty] public string? RepId { get; set; }

    [BindProperty] public DateOnly? StartsOn { get; set; }

    [BindProperty] public DateOnly? EndsOn { get; set; }

    /// <summary>The hours off for part of one day, as the manager typed them. Empty for whole days.</summary>
    [BindProperty] public string? Hours { get; set; }

    /// <summary>Why the absence was not saved.</summary>
    public string? Problem { get; private set; }

    /// <summary>Why an absence was not ended.</summary>
    public string? EndProblem { get; private set; }

    /// <summary>The absences that overlap with what was entered, or null.</summary>
    public RecordedAbsenceDto? Overlap { get; private set; }

    public AbsencePageDto Data { get; private set; } = null!;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    /// <summary>Records an absence. Sending it twice is safe.</summary>
    /// <param name="extendedStart">The first day of what the manager agreed to extend the existing absence to.</param>
    /// <param name="extendedEnd">Its last day.</param>
    /// <param name="extendedMinutes">Its part of a day, or null for whole days.</param>
    public async Task<IActionResult> OnPostAsync(
        DateOnly? extendedStart, DateOnly? extendedEnd, int? extendedMinutes, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(RepId))
            return await ExplainAsync(() => "Choose a rep.", cancellationToken, nameof(RepId));
        if (StartsOn is not { } first || EndsOn is not { } last)
            return await ExplainAsync(() => "Enter the first and the last day off.", cancellationToken,
                StartsOn is null ? nameof(StartsOn) : null, EndsOn is null ? nameof(EndsOn) : null);

        var days = new AbsentDaysDto(first, last, ReadMinutesOff());
        AbsentDaysDto? extended = extendedStart is { } start && extendedEnd is { } end
            ? new AbsentDaysDto(start, end, extendedMinutes)
            : null;
        ApiCallResult<RecordedAbsenceDto> result = await ReadAccessAsync(
            api.RecordAbsenceAsync(RepId, days, extended, cancellationToken));
        if (result.StatusCode == HttpStatusCode.BadRequest)
            return await ExplainAsync(() => ExplainRefusal(days), cancellationToken);
        if (result.Value is not { } answer)
            return StaffAccessFilter.Failure(result.StatusCode);

        if (answer.Days is not { } saved)
        {
            Overlap = answer;
            return await LoadAsync(cancellationToken);
        }

        StatusMessage = $"{answer.RepName} is off: {saved.Text}." + answer.VisitsOffTheirDay switch
        {
            0 => "",
            1 => " 1 visit was on these days and needs another day.",
            int visits => $" {visits} visits were on these days and need another day."
        };
        return RedirectToPage();
    }

    /// <summary>Ends an absence that the manager saw, or removes it when it has not begun.</summary>
    public async Task<IActionResult> OnPostEndAsync(
        int id, DateOnly? seenStart, DateOnly? seenEnd, int? seenMinutes, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || seenStart is not { } start || seenEnd is not { } end)
            return BadRequest();

        ApiCallResult<EndedAbsenceDto> result = await ReadAccessAsync(
            api.EndAbsenceAsync(id, new AbsentDaysDto(start, end, seenMinutes), cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            EndProblem = "This absence was changed or ended while you had this page open, so nothing was saved. " +
                "This is what is recorded now.";
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = result.Value.IsRemoved
            ? "The absence was removed. Visits that lost their day still need another, and what was decided about them " +
            "is undone."
            : "The absence was ended. Visits that lost their day still need another.";
        return RedirectToPage();
    }

    /// <summary>
    ///     The part of a day in <see cref="Hours" />, or null for whole days. What can't be read is 0, which the rules
    ///     refuse.
    /// </summary>
    private int? ReadMinutesOff()
    {
        if (string.IsNullOrWhiteSpace(Hours))
            return null;
        return Units.Read(Hours) is { } hours and > 0m and <= WorkingDayRules.MaxHours && decimal.IsInteger(hours * 60)
            ? (int)(hours * 60)
            : 0;
    }

    /// <summary>Says why the days were refused, and marks the field that it is about when the rules know it.</summary>
    private string ExplainRefusal(AbsentDaysDto days)
    {
        const string unknown = "These days could not be saved. Check them and try again.";
        if (Data.Reps.FirstOrDefault(rep => rep.Id == RepId) is not { } chosen)
            return unknown;

        var (field, message) = AbsenceRules.Validate(
            days.StartsOn, days.EndsOn, days.MinutesOff, Data.Today, chosen.WorkingDayMinutes);
        if (message is null)
            return unknown;

        ModelState.AddModelError(
            field switch
            {
                AbsenceRules.Field.Start => nameof(StartsOn),
                AbsenceRules.Field.End => nameof(EndsOn),
                _ => nameof(Hours)
            },
            message);
        return message;
    }

    /// <param name="describe">Says what was wrong, once the page is loaded.</param>
    private async Task<IActionResult> ExplainAsync(Func<string> describe, CancellationToken cancellationToken,
        params string?[] fields)
    {
        IActionResult page = await LoadAsync(cancellationToken);
        if (page is PageResult)
        {
            Problem = describe();
            foreach (string field in fields.OfType<string>())
                ModelState.AddModelError(field, Problem);
        }
        return page;
    }

    private protected override async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<AbsencePageDto> result = await ReadAccessAsync(api.GetAbsencesAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Data = result.Value;
        return Page();
    }
}

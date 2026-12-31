using Microsoft.AspNetCore.Mvc;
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
        if (FindMissingInput() is { } missing)
            return await ReloadAndExplainAsync(() => ApplyProblem(missing.Message, missing.Fields), cancellationToken);

        var days = new AbsentDaysDto(StartsOn!.Value, EndsOn!.Value, ReadMinutesOff());
        AbsentDaysDto? extended = extendedStart is { } start && extendedEnd is { } end
            ? new AbsentDaysDto(start, end, extendedMinutes)
            : null;
        return await FinishPostAsync(
            api.RecordAbsenceAsync(RepId!, days, extended, cancellationToken),
            answer => CompleteRecordingAsync(answer, cancellationToken),
            onBadRequestLoaded: () => Problem = ExplainRefusal(days),
            cancellationToken: cancellationToken);
    }

    /// <summary>Ends an absence that the manager saw, or removes it when it has not begun.</summary>
    public Task<IActionResult> OnPostEndAsync(
        int id, DateOnly? seenStart, DateOnly? seenEnd, int? seenMinutes, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || seenStart is not { } start || seenEnd is not { } end)
            return Task.FromResult<IActionResult>(BadRequest());

        return FinishPostAsync(
            api.EndAbsenceAsync(id, new AbsentDaysDto(start, end, seenMinutes), cancellationToken),
            ended => ended.IsRemoved
                ? "The absence was removed. Visits that lost their day still need another, and what was decided about them " +
                "is undone."
                : "The absence was ended. Visits that lost their day still need another.",
            _ => RedirectToPage(),
            () => EndProblem = "This absence was changed or ended while you had this page open, so nothing was saved. " +
                "This is what is recorded now.",
            cancellationToken);
    }

    private (string Message, string?[] Fields)? FindMissingInput()
    {
        if (string.IsNullOrEmpty(RepId))
            return ("Choose a rep.", [nameof(RepId)]);
        if (StartsOn is null || EndsOn is null)
            return ("Enter the first and the last day off.",
                [StartsOn is null ? nameof(StartsOn) : null, EndsOn is null ? nameof(EndsOn) : null]);
        return null;
    }

    private void ApplyProblem(string message, string?[] fields)
    {
        Problem = message;
        foreach (string field in fields.OfType<string>())
            ModelState.AddModelError(field, Problem);
    }

    private Task<IActionResult> CompleteRecordingAsync(
        RecordedAbsenceDto answer, CancellationToken cancellationToken)
    {
        if (answer.Days is not { } saved)
        {
            Overlap = answer;
            return LoadAsync(cancellationToken);
        }

        StatusMessage = FormatSavedMessage(answer, saved);
        return Task.FromResult<IActionResult>(RedirectToPage());
    }

    private static string FormatSavedMessage(RecordedAbsenceDto answer, AbsentDaysDto saved) =>
        $"{answer.RepName} is off: {saved.Text}." + answer.VisitsOffTheirDay switch
        {
            0 => "",
            1 => " 1 visit was on these days and needs another day.",
            int visits => $" {visits} visits were on these days and need another day."
        };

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

    private protected override Task<IActionResult> LoadAsync(CancellationToken cancellationToken) =>
        LoadPageAsync(api.GetAbsencesAsync(cancellationToken), data => Data = data);
}

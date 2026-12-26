using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>Captures leads for the signed-in rep and lists the ones that they have.</summary>
public sealed class LeadsModel(RepClient api) : StaffDataPageModel
{
    /// <summary>Stays the same however often the form is sent, so that the lead is saved once.</summary>
    [BindProperty] public Guid SubmissionId { get; set; }

    [BindProperty] public string? Description { get; set; }
    [BindProperty] public string? Source { get; set; }
    [BindProperty] public DateOnly? ActionableFrom { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public DateOnly Today { get; private set; }

    /// <summary>Those that the rep can follow up now, newest first.</summary>
    public LeadDto[] Active { get; private set; } = [];

    /// <summary>Those that wait for a day, first day first.</summary>
    public LeadDto[] Scheduled { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        SubmissionId = Guid.NewGuid();
        return await LoadAsync(cancellationToken) ?? Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // What the rep entered can be corrected. The submission id is the site's own.
        if (SubmissionId == Guid.Empty)
            return BadRequest();
        if (await LoadAsync(cancellationToken) is { } failure)
            return failure;

        CheckText(nameof(Description), Description, "Enter what it is and where.");
        CheckText(nameof(Source), Source, "Enter where the Lead came from.");
        if (ActionableFrom is { } day && LeadRules.FindActionableFromProblem(day, Today) is { } dayProblem)
            ModelState.AddModelError(nameof(ActionableFrom), dayProblem);
        if (!ModelState.IsValid)
            return Page();

        ApiCallResult<LeadDto> result = await ReadAccessAsync(api.CaptureLeadAsync(
            new CaptureLeadDto(SubmissionId, Description!, Source!, ActionableFrom), cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            // The rep went back to the form after saving it and changed it.
            SubmissionId = Guid.NewGuid();
            ModelState.Remove(nameof(SubmissionId));
            ErrorMessage = "You saved a Lead from this form before, and it is in your list. " +
                "To add this one as another Lead, save it again.";
            return Page();
        }

        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = saved.IsScheduled
            ? $"Saved as a Scheduled Lead: {saved.Description}. It becomes Active on {VisitDueDto.Format(saved.ActionableFrom!.Value)}."
            : $"Saved as an Active Lead: {saved.Description}.";
        return RedirectToPage();
    }

    private void CheckText(string field, string? text, string missing)
    {
        if (string.IsNullOrWhiteSpace(text))
            ModelState.AddModelError(field, missing);
        else if (text.Trim().Length > LeadRules.MaxTextLength)
            ModelState.AddModelError(field, $"Use at most {LeadRules.MaxTextLength} characters.");
    }

    /// <summary>Reads the rep's leads. Returns what to answer instead of the page when that fails.</summary>
    private async Task<IActionResult?> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepLeadsDto> result = await ReadAccessAsync(api.GetLeadsAsync(cancellationToken));
        if (result.Value is not { } mine)
            return StaffAccessFilter.Failure(result.StatusCode);

        Today = mine.Today;
        Active = [.. mine.Leads.Where(lead => !lead.IsScheduled)];
        Scheduled = [.. mine.Leads.Where(lead => lead.IsScheduled).OrderBy(lead => lead.ActionableFrom)];
        return null;
    }
}

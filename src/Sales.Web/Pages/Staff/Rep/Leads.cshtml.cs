using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>Captures leads for the signed-in rep, and lists, follows up and closes the ones that they have.</summary>
public sealed class LeadsModel(RepClient api) : StaffDataPageModel
{
    /// <summary>Stays the same however often the form is sent, so that the lead is saved once.</summary>
    [BindProperty] public Guid SubmissionId { get; set; }

    [BindProperty] public string? Description { get; set; }
    [BindProperty] public string? Source { get; set; }
    [BindProperty] public DateOnly? ActionableFrom { get; set; }

    /// <summary>"scheduled", "dead" or "converted" for those leads. Anything else lists the active and stale ones.</summary>
    [BindProperty(SupportsGet = true)] public string? Show { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public DateOnly Today { get; private set; }

    /// <summary>The lead that the rep tried to close without a usable reason, and what they entered.</summary>
    public (int Id, string? Reason, string Problem)? Closing { get; private set; }

    /// <summary>Those that nothing has happened with for too long, longest first.</summary>
    public LeadDto[] Stale { get; private set; } = [];

    /// <summary>Those that the rep can follow up now, newest first.</summary>
    public LeadDto[] Active { get; private set; } = [];

    /// <summary>Those that wait for a day, first day first.</summary>
    public LeadDto[] Scheduled { get; private set; } = [];

    /// <summary>Those that the rep closed, last closed first.</summary>
    public LeadDto[] Dead { get; private set; } = [];

    /// <summary>Those that the rep visited, last visited first.</summary>
    public LeadDto[] Converted { get; private set; } = [];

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
        return RedirectToPage(new { show = saved.IsScheduled ? "scheduled" : null });
    }

    public async Task<IActionResult> OnPostFollowUpAsync(int id, CancellationToken cancellationToken)
    {
        ApiCallResult<LeadDto> result = await ReadAccessAsync(api.FollowUpLeadAsync(id, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
            return await ShowAgainAsync("That Lead can't be followed up now. It is Scheduled, Dead or Converted.", cancellationToken);
        if (result.Value is not { } lead)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Followed up today: {lead.Description}.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCloseAsync(int id, string? reason, CancellationToken cancellationToken)
    {
        string? problem = string.IsNullOrWhiteSpace(reason) ? "Enter why you are closing this Lead."
            : reason.Trim().Length > LeadRules.MaxTextLength ? $"Use at most {LeadRules.MaxTextLength} characters."
            : null;
        if (problem is not null)
        {
            Closing = (id, reason, problem);
            return await ShowAgainAsync(null, cancellationToken);
        }

        ApiCallResult<LeadDto> result = await ReadAccessAsync(api.CloseLeadAsync(id, reason!, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
            return await ShowAgainAsync("That Lead is not open any more. It is under Dead or Converted.", cancellationToken);
        if (result.Value is not { } lead)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Marked as Dead: {lead.Description}.";
        return RedirectToPage(new { show = Show });
    }

    private async Task<IActionResult> ShowAgainAsync(string? error, CancellationToken cancellationToken)
    {
        SubmissionId = Guid.NewGuid();
        ErrorMessage = error;
        return await LoadAsync(cancellationToken) ?? Page();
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
        Stale = [.. mine.Leads.Where(lead => lead.IsStale).OrderByDescending(lead => lead.WeeksQuiet)];
        Active = [.. mine.Leads.Where(lead => lead is { IsActionable: true, IsStale: false })];
        Scheduled = [.. mine.Leads.Where(lead => lead.IsScheduled).OrderBy(lead => lead.ActionableFrom)];
        Dead = [.. mine.Leads.Where(lead => lead.IsDead).OrderByDescending(lead => lead.ClosedOn)];
        Converted = [.. mine.Leads.Where(lead => lead.IsConverted).OrderByDescending(lead => lead.ConvertedOn)];
        return null;
    }
}

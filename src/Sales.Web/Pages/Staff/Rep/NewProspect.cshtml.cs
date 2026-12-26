using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>Turns a lead that the signed-in rep is visiting into a prospect, starting from what the lead says.</summary>
public sealed class NewProspectModel(RepClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int LeadId { get; set; }

    /// <summary>Stays the same however often the form is sent, so that the prospect is saved once.</summary>
    [BindProperty] public Guid SubmissionId { get; set; }

    [BindProperty, Required(ErrorMessage = "Enter a name.")]
    [StringLength(CustomerDirectory.MaxNameLength, ErrorMessage = "Use at most {1} characters.")]
    public string? Name { get; set; }

    /// <summary>The start of the name of the town to find. While it is empty, the lead's own text finds the town.</summary>
    [BindProperty, StringLength(GeographyLevel.MaxNameLength, ErrorMessage = "Use at most {1} characters.")]
    public string? Town { get; set; }

    [BindProperty, Required(ErrorMessage = "Choose a town.")] public int? TownId { get; set; }

    [BindProperty, StringLength(ProspectRules.MaxNotesLength, ErrorMessage = "Use at most {1} characters.")]
    public string? Notes { get; set; }

    public string? ErrorMessage { get; private set; }

    public LeadDto Lead { get; private set; } = null!;

    /// <summary>The towns to choose from.</summary>
    public TownMatchesDto Towns { get; private set; } = new([], false);

    public string? TownHint =>
        Towns.HasMore ? "There are more towns than these. If yours is not listed, type more of its name."
        : Towns.Items.Length > 0 ? null
        : string.IsNullOrWhiteSpace(Town) ? "Type the start of the town's name and choose Find town."
        : $"No active town starts with “{Town.Trim()}”. Check the spelling, or ask Head Office to add the town.";

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (await LoadAsync(cancellationToken) is { } failure)
            return failure;

        SubmissionId = Guid.NewGuid();

        // The notes keep all that the lead says, because the rep replaces the name with the real one.
        Name = Lead.Description.Length > CustomerDirectory.MaxNameLength
            ? Lead.Description[..CustomerDirectory.MaxNameLength].TrimEnd()
            : Lead.Description;
        Notes = $"{Lead.Description}\n{Lead.Source}";
        return Page();
    }

    /// <summary>Finds towns and keeps what the rep entered.</summary>
    public async Task<IActionResult> OnPostFindTownAsync(CancellationToken cancellationToken)
    {
        // Nothing else has to be right yet.
        foreach (string field in new[] { nameof(Name), nameof(TownId), nameof(Notes) })
            ModelState.Remove(field);
        return await LoadAsync(cancellationToken) ?? Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // What the rep entered can be corrected. The submission id is the site's own.
        if (SubmissionId == Guid.Empty)
            return BadRequest();
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken) ?? Page();

        ApiCallResult<ProspectDto> result = await ReadAccessAsync(api.CreateProspectAsync(
            new CreateProspectDto(SubmissionId, LeadId, Name!, TownId!.Value, Notes), cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "This Prospect was not saved, because the Lead has changed. Open it again from My Leads.";
            return await LoadAsync(cancellationToken) ?? Page();
        }

        if (result.StatusCode == HttpStatusCode.BadRequest)
        {
            ModelState.AddModelError(nameof(TownId), "This town can't be used any more. Choose another.");
            return await LoadAsync(cancellationToken) ?? Page();
        }

        if (result.Value is not { } saved)
            return StaffAccessFilter.Failure(result.StatusCode);

        TempData[nameof(LeadsModel.StatusMessage)] = $"Saved as a Prospect: {saved.Text}. The Lead is Converted.";
        return RedirectToPage("./Leads", new { show = "converted" });
    }

    /// <summary>Reads the lead and the towns to offer. Returns what to answer instead of the page when that fails.</summary>
    private async Task<IActionResult?> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<ProspectStartDto> start = await ReadAccessAsync(api.StartProspectAsync(LeadId, cancellationToken));
        if (start.Value is not { } from)
            return StaffAccessFilter.Failure(start.StatusCode);

        Lead = from.Lead;
        Towns = from.Towns;
        if (string.IsNullOrWhiteSpace(Town) || Town.Length > GeographyLevel.MaxNameLength)
            return null;

        ApiCallResult<TownMatchesDto> found = await ReadAccessAsync(api.FindTownsAsync(Town, cancellationToken));
        if (found.Value is not { } towns)
            return StaffAccessFilter.Failure(found.StatusCode);

        Towns = towns;
        return null;
    }
}

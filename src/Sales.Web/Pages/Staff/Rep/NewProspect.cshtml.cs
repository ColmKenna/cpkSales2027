using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>
///     Saves a prospect while the signed-in rep is in the shop. It starts from a lead that they are visiting, or empty.
/// </summary>
public sealed class NewProspectModel(RepClient api) : CompetitorNotePageModel
{
    public static readonly string[] Levels = ["High", "Medium", "Low"];

    /// <summary>The lead that the rep is visiting, or null when they walked in without one.</summary>
    [BindProperty(SupportsGet = true)] public int? LeadId { get; set; }

    /// <summary>Stays the same however often the form is sent, so that the prospect is saved once.</summary>
    [BindProperty] public Guid SubmissionId { get; set; }

    [BindProperty] public string? Name { get; set; }

    /// <summary>The start of the name of the town to find. While it is empty, the lead's own text finds the town.</summary>
    [BindProperty] public string? Town { get; set; }

    [BindProperty] public int? TownId { get; set; }

    /// <summary>One of <see cref="Levels" />, or null while the rep has not chosen.</summary>
    [BindProperty] public string? Susceptibility { get; set; }

    // The browser counts a line break as one character but sends two.
    [BindProperty] public string? SusceptibilityNotes { get; set => field = value?.ReplaceLineEndings("\n"); }

    [BindProperty] public string? Notes { get; set => field = value?.ReplaceLineEndings("\n"); }

    /// <summary>A number as text with a decimal point, as the script writes it. So are the other two.</summary>
    [BindProperty] public string? Latitude { get; set; }

    [BindProperty] public string? Longitude { get; set; }
    [BindProperty] public string? Accuracy { get; set; }

    public string? ErrorMessage { get; private set; }

    /// <summary>Null when there is none.</summary>
    public LeadDto? Lead { get; private set; }

    /// <summary>The towns to choose from.</summary>
    public TownMatchesDto Towns { get; private set; } = new([], false);

    public string? TownHint =>
        Towns.HasMore ? "There are more towns than these. If yours is not listed, type more of its name."
        : Towns.Items.Length > 0 ? null
        : string.IsNullOrWhiteSpace(Town) ? "Type the start of the town's name and choose Find town."
        : $"No active town starts with “{Town.Trim()}”. Check the spelling, or ask Head Office to add the town.";

    /// <summary>What the script shows after it reads a position, for when the page is shown again.</summary>
    public string PositionText => ReadPosition() is { } position
        ? $"Position added: {new ProspectPositionDto(new PositionDto(position.Latitude, position.Longitude), position.AccuracyMetres).Text}."
        : "Tap this while you are in the shop.";

    private protected override RepClient Api => api;

    public override CompetitorNoteWording Wording { get; } = new(
        "What they sell",
        "Write down which products they sell now. You can link a note to our products, to a Range or to a category.",
        "Add what they sell",
        $"A Prospect can have up to {CallLimits.MaxCompetitorNotes} notes about what they sell.",
        "Likely products");

    public override IDictionary<string, string> FormRoute => LeadId is { } id
        ? new Dictionary<string, string> { ["leadId"] = id.ToString(CultureInfo.InvariantCulture) }
        : [];

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        SubmissionId = Guid.NewGuid();
        IActionResult page = await ShowPageAsync(cancellationToken);
        if (Lead is not null)
        {
            // The notes keep all that the lead says, because the rep replaces the name with the real one.
            Name = Lead.Description.Length > CustomerDirectory.MaxNameLength
                ? Lead.Description[..CustomerDirectory.MaxNameLength].TrimEnd()
                : Lead.Description;
            Notes = $"{Lead.Description}\n{Lead.Source}";
        }

        return page;
    }

    /// <summary>Shows the form again: to find towns, or when the popover closes.</summary>
    public Task<IActionResult> OnPostEditAsync(CancellationToken cancellationToken) => ShowPageAsync(cancellationToken);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // Every field that the rep enters is text that Validate checks, or a choice. The submission id is the site's own.
        if (!ModelState.IsValid || SubmissionId == Guid.Empty)
            return BadRequest();

        Validate();
        if (!ModelState.IsValid)
        {
            ErrorMessage = "The Prospect is not saved yet. Correct what is marked below.";
            return await ShowPageAsync(cancellationToken);
        }

        ApiCallResult<ProspectDto> result = await ReadAccessAsync(api.CreateProspectAsync(
            new CreateProspectDto(
                SubmissionId, LeadId, Name!, TownId!.Value, Susceptibility!, SusceptibilityNotes, NoteEntries, Notes,
                ReadPosition()),
            cancellationToken));
        if (result.Value is { } saved)
        {
            TempData[nameof(ProspectsModel.StatusMessage)] =
                $"Saved as a Prospect: {saved.Text}.{(LeadId is null ? null : " The Lead is Converted.")}";
            return RedirectToPage("./Prospects");
        }

        switch (result.StatusCode)
        {
            case HttpStatusCode.Conflict when LeadId is not null:
                ErrorMessage = "This Prospect was not saved, because the Lead has changed. Open it again from My Leads.";
                break;
            case HttpStatusCode.Conflict:
                // The rep went back to the form after saving it and changed it.
                SubmissionId = Guid.NewGuid();
                ErrorMessage = "You saved a Prospect from this form before, and it is in your list. " +
                    "To add this one as another Prospect, save it again.";
                break;
            case HttpStatusCode.BadRequest:
                ModelState.AddModelError(nameof(TownId), "This town can't be used any more. Choose another.");
                break;
            case HttpStatusCode.UnprocessableEntity:
                ErrorMessage = "The Prospect is not saved yet. Under What they sell, remove the products that are no longer " +
                    "available to you, and check the categories and Ranges.";
                break;
            default:
                return StaffAccessFilter.Failure(result.StatusCode);
        }

        return await ShowPageAsync(cancellationToken);
    }

    private void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name))
            ModelState.AddModelError(nameof(Name), "Enter a name.");
        CheckLength(nameof(Name), Name, CustomerDirectory.MaxNameLength);
        if (TownId is null)
            ModelState.AddModelError(nameof(TownId), "Choose a town.");
        if (!Levels.Contains(Susceptibility))
            ModelState.AddModelError(nameof(Susceptibility), "Choose High, Medium or Low.");
        CheckLength(nameof(SusceptibilityNotes), SusceptibilityNotes, ProspectRules.MaxSusceptibilityNotesLength);
        CheckLength(nameof(Notes), Notes, ProspectRules.MaxNotesLength);
        ValidateNotes();
    }

    private void CheckLength(string field, string? text, int maxLength)
    {
        if (text?.Trim().Length > maxLength)
            ModelState.AddModelError(field, $"Use at most {maxLength} characters.");
    }

    /// <summary>Returns null when the form has no position that can be used. The script adds none that is too rough.</summary>
    private ReadPositionDto? ReadPosition() =>
        PositionDto.ReadNumber(Latitude) is { } latitude && PositionDto.ReadNumber(Longitude) is { } longitude &&
        PositionDto.ReadNumber(Accuracy) is { } metres && PositionRules.IsPosition(latitude, longitude) &&
        PositionRules.IsAccurate(metres)
            ? new ReadPositionDto(latitude, longitude, metres)
            : null;

    /// <summary>Reads the lead, the towns to offer and what the notes are linked to.</summary>
    private protected override async Task<IActionResult> ShowPageAsync(CancellationToken cancellationToken)
    {
        if (LeadId is { } leadId)
        {
            ApiCallResult<ProspectStartDto> start = await ReadAccessAsync(api.StartProspectAsync(leadId, cancellationToken));
            if (start.Value is not { } from)
                return StaffAccessFilter.Failure(start.StatusCode);
            (Lead, Towns) = (from.Lead, from.Towns);
        }

        CheckLength(nameof(Town), Town, GeographyLevel.MaxNameLength);
        if (!string.IsNullOrWhiteSpace(Town) && Town.Trim().Length <= GeographyLevel.MaxNameLength)
        {
            ApiCallResult<TownMatchesDto> found = await ReadAccessAsync(api.FindTownsAsync(Town, cancellationToken));
            if (found.Value is not { } towns)
                return StaffAccessFilter.Failure(found.StatusCode);
            Towns = towns;
        }

        if (await LoadNoteProductsAsync(cancellationToken) is { } failure)
            return failure;

        // Without a lead or a town this is the only call that confirms the rep's role, so it is always made.
        if (await LoadCategoriesAsync(cancellationToken) is { } unread)
            return unread;
        if (await LoadNoteRangesAsync(cancellationToken) is { } unlisted)
            return unlisted;
        ClearMissingChoices();
        ForgetSentValues();
        return Page();
    }
}

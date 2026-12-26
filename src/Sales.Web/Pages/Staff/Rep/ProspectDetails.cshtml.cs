using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>
///     Shows what the signed-in rep saved about a prospect, and lets them add what they had no time for in the shop. Any
///     of it can be left for later. Changing the susceptibility is a form of its own, because each choice is kept.
/// </summary>
public sealed class ProspectDetailsModel(RepClient api) : StaffDataPageModel
{
    /// <summary>What the rep goes on to do at the prospect.</summary>
    internal const string RecordCall = "call", NewOrder = "order";

    private const string ClosedMessage =
        "Your changes were not saved, because Head Office closed this Prospect in the meantime.";

    private const string CustomerMessage =
        "Your changes were not saved, because this Prospect became a customer in the meantime.";

    [BindProperty(SupportsGet = true)] public int ProspectId { get; set; }

    /// <summary>Which version of the details the rep is changing.</summary>
    [BindProperty] public int Revision { get; set; }

    // The browser counts a line break as one character but sends two.
    [BindProperty] public string? Address { get; set => field = value?.ReplaceLineEndings("\n"); }

    [BindProperty] public string? MainContact { get; set; }
    [BindProperty] public int? LocationTypeId { get; set; }

    /// <summary>One of <see cref="NewProspectModel.Levels" />, or null while the rep has not chosen.</summary>
    [BindProperty] public string? Susceptibility { get; set; }

    [BindProperty] public string? SusceptibilityNotes { get; set => field = value?.ReplaceLineEndings("\n"); }

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    /// <summary>Whether the form that changes the susceptibility is open, because the rep has to correct it.</summary>
    public bool IsRating { get; private set; }

    public ProspectRecordDto Prospect { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (await LoadAsync(cancellationToken) is { } failure)
            return failure;

        ShowSavedDetails();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // The rep types only text here, which is checked below. The rest is the page's own.
        if (!ModelState.IsValid)
            return BadRequest();

        CheckLength(nameof(Address), Address, ProspectRules.MaxAddressLength);
        CheckLength(nameof(MainContact), MainContact, CustomerDirectory.MaxNameLength);
        if (ModelState.IsValid)
        {
            ApiCallResult<ProspectProgressDto> result = await ReadAccessAsync(api.CompleteProspectAsync(
                ProspectId, Revision, new ProspectDetailsDto(Address, MainContact, LocationTypeId), cancellationToken));
            if (result.Value is { } progress)
            {
                StatusMessage = progress.ToComplete.Length == 0
                    ? "Saved. This Prospect is complete."
                    : $"Saved. Still to complete: {progress.ToCompleteText}.";
                return RedirectToPage(new { ProspectId });
            }

            switch (result.StatusCode)
            {
                case HttpStatusCode.Conflict:
                    if (await LoadAsync(cancellationToken) is { } unread)
                        return unread;

                    // What the rep typed is gone, because it was a change to details that are not there any more.
                    ShowSavedDetails();
                    ErrorMessage = Prospect.Outcome is not null ? ClosedMessage
                        : Prospect.CustomerSince is not null ? CustomerMessage
                        : "Your changes were not saved, because these details were changed on another page. " +
                        "They are shown as they are now. Make your changes again.";
                    return Page();
                case HttpStatusCode.BadRequest:
                    ModelState.AddModelError(
                        nameof(LocationTypeId), "This Location Type can't be chosen any more. Choose another.");
                    break;
                default:
                    return StaffAccessFilter.Failure(result.StatusCode);
            }
        }

        ErrorMessage = "Your changes are not saved yet. Correct what is marked below.";
        return await LoadAsync(cancellationToken) ?? Page();
    }

    public async Task<IActionResult> OnPostRateAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        if (!NewProspectModel.Levels.Contains(Susceptibility))
            ModelState.AddModelError(nameof(Susceptibility), "Choose High, Medium or Low.");
        CheckLength(nameof(SusceptibilityNotes), SusceptibilityNotes, ProspectRules.MaxSusceptibilityNotesLength);
        if (ModelState.IsValid)
        {
            ApiCallResult<ProspectRatingDto> result = await ReadAccessAsync(
                api.RateProspectAsync(ProspectId, Susceptibility!, SusceptibilityNotes, cancellationToken));
            if (result.Value is { } rating)
            {
                StatusMessage = $"Susceptibility is now {rating.Susceptibility}.";
                return RedirectToPage(new { ProspectId });
            }

            if (result.StatusCode != HttpStatusCode.Conflict)
                return StaffAccessFilter.Failure(result.StatusCode);
            if (await LoadAsync(cancellationToken) is { } unread)
                return unread;

            ShowSavedDetails();
            ErrorMessage = Prospect.CustomerSince is null ? ClosedMessage : CustomerMessage;
            return Page();
        }

        if (await LoadAsync(cancellationToken) is { } failure)
            return failure;

        ShowSavedDetails();
        IsRating = true;
        ErrorMessage = "The Susceptibility is not changed yet. Correct what is marked below.";
        return Page();
    }

    /// <summary>Goes on to a new call or order at the prospect, which gets a location for them the first time.</summary>
    /// <param name="next"><see cref="RecordCall" /> or <see cref="NewOrder" />.</param>
    public async Task<IActionResult> OnPostOpenAsync(string? next, CancellationToken cancellationToken)
    {
        if (next is not (RecordCall or NewOrder))
            return BadRequest();

        ApiCallResult<ProspectLocationDto> result = await ReadAccessAsync(
            api.OpenProspectLocationAsync(ProspectId, cancellationToken));
        if (result.Value is { LocationId: var locationId })
            return RedirectToPage(next == RecordCall ? "./RecordCall" : "./OrderEntry", new { locationId });
        if (result.StatusCode != HttpStatusCode.Conflict)
            return StaffAccessFilter.Failure(result.StatusCode);
        if (await LoadAsync(cancellationToken) is { } unread)
            return unread;

        ShowSavedDetails();
        ErrorMessage = Prospect.Outcome is not null
            ? "You can't record anything here, because Head Office closed this Prospect in the meantime."
            : "You can't record anything here, because this Location is no longer assigned to you.";
        return Page();
    }

    private void CheckLength(string field, string? text, int maxLength)
    {
        if (text?.Trim().Length > maxLength)
            ModelState.AddModelError(field, $"Use at most {maxLength} characters.");
    }

    /// <summary>Fills the form with what is saved, whatever was sent.</summary>
    private void ShowSavedDetails()
    {
        Revision = Prospect.Revision;
        (Address, MainContact, LocationTypeId) = Prospect.Details;
        foreach (string field in new[] { nameof(Revision), nameof(Address), nameof(MainContact), nameof(LocationTypeId) })
            ModelState.Remove(field);
    }

    /// <summary>Reads the prospect. Returns what to answer instead of the page when that fails.</summary>
    private async Task<IActionResult?> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<ProspectRecordDto> result = await ReadAccessAsync(api.FindProspectAsync(ProspectId, cancellationToken));
        if (result.Value is not { } prospect)
            return StaffAccessFilter.Failure(result.StatusCode);

        Prospect = prospect;
        return null;
    }
}

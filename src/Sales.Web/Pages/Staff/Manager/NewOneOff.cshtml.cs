using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     Asks for one visit at a location, outside its recurring ones. It is the Primary Rep's unless the manager chooses
///     another rep, who then only makes this visit.
/// </summary>
public sealed class NewOneOffModel(ManagerClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int Id { get; set; }

    /// <summary>Stays the same however often the form is sent, so that the visit is created once.</summary>
    [BindProperty] public Guid Key { get; set; }

    [BindProperty] public string? RepId { get; set; }

    /// <summary>The Primary Rep when the page was shown.</summary>
    [BindProperty] public string? SeenOwnerId { get; set; }

    [BindProperty] public DateOnly? StartsOn { get; set; }
    [BindProperty] public DateOnly? EndsOn { get; set; }
    [BindProperty] public string? Reason { get; set; }
    [BindProperty] public int? ReasonTypeId { get; set; }
    [BindProperty] public DateOnly? SuggestedOn { get; set; }

    /// <summary>How long the visit takes as text, so that what cannot be read is not taken for none.</summary>
    [BindProperty] public string? Minutes { get; set; }

    public string? ErrorMessage { get; private set; }

    public OneOffFormDto Form { get; private set; } = null!;

    public OneOffDetailsDto Details => Form.Details;

    /// <summary>Whether the location's Primary Rep can be asked for the visit.</summary>
    public bool IsOwnerRep => Array.Exists(Form.Reps, rep => rep.Id == Details.OwnerId);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();
        if (await LoadFormAsync(cancellationToken) is { } failure)
            return failure;

        Key = Guid.NewGuid();
        StartsOn = Details.Today;
        EndsOn = Details.Today.AddDays(VisitPlanRules.DueSoonDays);
        ShowOwner();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // What the reader entered can be corrected. The rest of the form is the site's own.
        if (Key == Guid.Empty || ModelState.Any(field => field.Value?.Errors.Count > 0 &&
                field.Key is not (nameof(StartsOn) or nameof(EndsOn) or nameof(SuggestedOn))))
            return BadRequest();
        if (await LoadFormAsync(cancellationToken) is { } failure)
            return failure;

        int? minutes = ModelState.ReadMinutes(Minutes, nameof(Minutes));
        CheckEntries();
        if (!ModelState.IsValid)
            return Page();

        ApiCallResult<SavedOneOffDto> result = await ReadAccessAsync(api.CreateOneOffAsync(
            Id,
            new NewOneOffDto(
                Key,
                RepId!,
                string.IsNullOrEmpty(SeenOwnerId) ? null : SeenOwnerId,
                StartsOn!.Value,
                EndsOn!.Value,
                Reason,
                ReasonTypeId,
                SuggestedOn,
                minutes),
            cancellationToken));
        if (result.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest)
        {
            if (await LoadFormAsync(cancellationToken) is { } gone)
                return gone;

            if (result.StatusCode == HttpStatusCode.Conflict)
                ShowOwner();
            ErrorMessage = "Nothing was saved, because this Location has changed. Check who makes the visit and save it again.";
            return Page();
        }

        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"The one-off visit is added. {Array.Find(Form.Reps, rep => rep.Id == RepId)!.Name} can see it now.";
        return RedirectToPage("./LocationCoverage", new { Id });
    }

    /// <summary>Marks each field that can't be saved as it is, compared with the form as it is now.</summary>
    private void CheckEntries()
    {
        if (!Array.Exists(Form.Reps, rep => rep.Id == RepId))
            ModelState.AddModelError(nameof(RepId), "Choose who makes the visit.");
        if (CampaignRules.FindWindowProblem(StartsOn, EndsOn, Details.Today) is { } windowProblem)
            ModelState.AddModelError(nameof(EndsOn), windowProblem);
        else if (SuggestedOn is { } day &&
                 OneOffRules.FindSuggestedDayProblem(day, StartsOn!.Value, EndsOn!.Value) is { } dayProblem)
            ModelState.AddModelError(nameof(SuggestedOn), dayProblem);
        if (Reason?.Trim().Length > CampaignRules.MaxReasonLength)
            ModelState.AddModelError(nameof(Reason), $"Use at most {CampaignRules.MaxReasonLength} characters.");
        if (ReasonTypeId is not null && !Array.Exists(Details.ReasonTypes, type => type.Id == ReasonTypeId))
            ModelState.AddModelError(nameof(ReasonTypeId), "Choose a type from the list.");
    }

    /// <summary>Starts from the Primary Rep that the location has now.</summary>
    private void ShowOwner()
    {
        SeenOwnerId = Details.OwnerId;
        RepId = IsOwnerRep ? Details.OwnerId : null;
        ModelState.Remove(nameof(SeenOwnerId));
        ModelState.Remove(nameof(RepId));
    }

    /// <summary>Reads the form. Returns what to answer instead of the page when that fails.</summary>
    private async Task<IActionResult?> LoadFormAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<OneOffFormDto> result = await ReadAccessAsync(api.GetOneOffFormAsync(Id, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Form = result.Value;
        return null;
    }
}

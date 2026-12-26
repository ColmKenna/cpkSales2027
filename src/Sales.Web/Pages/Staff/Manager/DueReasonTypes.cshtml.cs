using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     The kinds of reason that a manager can give for a visit. The page has one form, which adds a type or changes the
///     one that was chosen. Archiving takes two steps: choosing a type asks about it, and only the answer archives it.
/// </summary>
public sealed class DueReasonTypesModel(ManagerClient api) : StaffDataPageModel
{
    /// <summary>The type to change, or null to add one.</summary>
    [BindProperty(SupportsGet = true)] public int? ChangeId { get; set; }

    /// <summary>The type to ask about.</summary>
    [BindProperty(SupportsGet = true)] public int? ArchiveId { get; set; }

    [BindProperty] public string? Name { get; set; }

    [BindProperty] public string? Icon { get; set; }

    [BindProperty] public string? Colour { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public MaintainedReasonTypeDto[] Types { get; private set; } = [];

    /// <summary>The type to change, if one was chosen.</summary>
    public MaintainedReasonTypeDto? ToChange => Array.Find(Types, item => item.Type.Id == ChangeId);

    /// <summary>The active type to ask about archiving, if one was chosen.</summary>
    public MaintainedReasonTypeDto? ToArchive =>
        Array.Find(Types, item => item.Type.Id == ArchiveId && !item.IsArchived);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();
        if (await LoadAsync(cancellationToken) is { } failure)
            return failure;

        if (ToChange is { Type: var type })
            (Name, Icon, Colour) = (type.Name, type.Icon, type.Colour);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        string name = Name?.Trim() ?? "";
        if (name.Length is 0 or > CampaignRules.MaxReasonTypeNameLength)
            ModelState.AddModelError(
                nameof(Name), $"Enter a name of up to {CampaignRules.MaxReasonTypeNameLength} characters.");
        if (!DueReasonTypeDto.Icons.Contains(Icon))
            ModelState.AddModelError(nameof(Icon), "Choose an icon.");
        if (!DueReasonTypeDto.Colours.Contains(Colour))
            ModelState.AddModelError(nameof(Colour), "Choose a colour.");
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken) ?? Page();

        ApiCallResult<MaintainedReasonTypeDto> result = await ReadAccessAsync(
            api.SaveReasonTypeAsync(ChangeId, name, Icon!, Colour!, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), "Another type already has this name. It may be archived.");
            return await LoadAsync(cancellationToken) ?? Page();
        }

        return Finish(result, type => ChangeId is null ? $"Added {type.Name}." : $"Saved {type.Name}.");
    }

    public Task<IActionResult> OnPostArchiveAsync(int typeId, CancellationToken cancellationToken) =>
        SetArchivedAsync(typeId, true, type => $"Archived {type.Name}.", cancellationToken);

    public Task<IActionResult> OnPostUnarchiveAsync(int typeId, CancellationToken cancellationToken) =>
        SetArchivedAsync(typeId, false, type => $"{type.Name} is active again.", cancellationToken);

    private async Task<IActionResult> SetArchivedAsync(
        int typeId, bool isArchived, Func<DueReasonTypeDto, string> describe, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        return Finish(
            await ReadAccessAsync(api.SetReasonTypeArchivedAsync(typeId, isArchived, cancellationToken)), describe);
    }

    private IActionResult Finish(
        ApiCallResult<MaintainedReasonTypeDto> result, Func<DueReasonTypeDto, string> describe)
    {
        if (result.Value is not { Type: var type })
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = describe(type);
        return RedirectToPage();
    }

    /// <summary>Reads the list. Returns what to answer instead of the page when that fails.</summary>
    private async Task<IActionResult?> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<MaintainedReasonTypeDto[]> result = await ReadAccessAsync(api.GetReasonTypesAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Types = result.Value;
        return ChangeId is not null && ToChange is null ? StaffAccessFilter.Failure(HttpStatusCode.NotFound) : null;
    }
}

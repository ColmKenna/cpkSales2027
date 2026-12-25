using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     The restriction groups. A group that no product or rep uses can be deleted, and one in use can only be
///     archived. Both take two steps: choosing a group opens this page with a question about it, and only the
///     answer changes anything.
/// </summary>
public sealed class RestrictionGroupsModel(HeadOfficeRestrictionGroupClient api) : StaffDataPageModel
{
    /// <summary>The group to ask about.</summary>
    [BindProperty(SupportsGet = true)] public int? ConfirmId { get; set; }

    // Not marked as required, because the page's other forms do not send it.
    [BindProperty, StringLength(CatalogLimits.MaxRestrictionGroupNameLength)] public string? Name { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public RestrictionGroupDto[] Groups { get; private set; } = [];

    /// <summary>The unused group to ask about deleting, if one was chosen.</summary>
    public RestrictionGroupDto? ToDelete => Array.Find(Groups, group => group.Id == ConfirmId && !group.IsUsed);

    /// <summary>The group in use to ask about archiving, if one was chosen.</summary>
    public RestrictionGroupDto? ToArchive =>
        Array.Find(Groups, group => group.Id == ConfirmId && group is { IsUsed: true, IsArchived: false });

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    public async Task<IActionResult> OnPostAddAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Name))
            ModelState.AddModelError(nameof(Name), "Enter a name.");
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<RestrictionGroupDto> result = await ReadAccessAsync(
            api.AddRestrictionGroupAsync(Name!, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), "An active or archived group already has this name.");
            return await LoadAsync(cancellationToken);
        }

        return Finish(result, group => $"Added {group.Name}.");
    }

    public async Task<IActionResult> OnPostDeleteAsync(int groupId, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<RestrictionGroupDto> result = await ReadAccessAsync(
            api.DeleteRestrictionGroupAsync(groupId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "A product or a rep has just started using this group, so it was not deleted.";
            return await LoadAsync(cancellationToken);
        }

        return Finish(result, group => $"Deleted {group.Name}.");
    }

    public async Task<IActionResult> OnPostArchiveAsync(int groupId, CancellationToken cancellationToken) =>
        ModelState.IsValid
            ? Finish(
                await ReadAccessAsync(api.SetRestrictionGroupArchivedAsync(groupId, true, cancellationToken)),
                group => $"Archived {group.Name}.")
            : BadRequest();

    public async Task<IActionResult> OnPostUnarchiveAsync(int groupId, CancellationToken cancellationToken) =>
        ModelState.IsValid
            ? Finish(
                await ReadAccessAsync(api.SetRestrictionGroupArchivedAsync(groupId, false, cancellationToken)),
                group => $"{group.Name} is active again.")
            : BadRequest();

    private IActionResult Finish(ApiCallResult<RestrictionGroupDto> result, Func<RestrictionGroupDto, string> describe)
    {
        if (result.Value is not { } group)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = describe(group);
        return RedirectToPage(new { ConfirmId = (int?)null });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RestrictionGroupDto[]> result = await ReadAccessAsync(
            api.GetRestrictionGroupsAsync(cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Groups = result.Value;
        return Page();
    }
}

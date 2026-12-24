using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Manager;

/// <summary>
///     One rep's permissions for restriction groups. Granting saves at once. Removing takes two steps: choosing a
///     group opens this page with a warning about it, and only the answer changes anything.
/// </summary>
public sealed class RepPermissionDetailsModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public string RepId { get; set; } = string.Empty;

    /// <summary>The group to ask about removing.</summary>
    [BindProperty(SupportsGet = true)] public int? RemoveId { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public RepPermissionDetailsDto Rep { get; private set; } = null!;

    /// <summary>The permission to ask about, or null when none was chosen or the rep no longer has it.</summary>
    public GroupPermissionDto? ToRemove =>
        Array.Find(Rep.Groups, group => group.Id == RemoveId && group.IsActive is not null);

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    public async Task<IActionResult> OnPostGrantAsync(int groupId, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<PermissionChangeDto> result = await ReadAccessAsync(
            api.SetRepPermissionAsync(RepId, groupId, isGranted: true, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "This group has just been archived, so the permission was not granted.";
            return await LoadAsync(cancellationToken);
        }

        return Finish(result, change => $"{change.Rep} now has permission for {change.Group}.");
    }

    public async Task<IActionResult> OnPostRemoveAsync(int groupId, CancellationToken cancellationToken) =>
        ModelState.IsValid
            ? Finish(
                await ReadAccessAsync(api.SetRepPermissionAsync(RepId, groupId, isGranted: false, cancellationToken)),
                change => $"{change.Rep} no longer has permission for {change.Group}.")
            : BadRequest();

    private IActionResult Finish(ApiCallResult<PermissionChangeDto> result, Func<PermissionChangeDto, string> describe)
    {
        if (result.Value is not { } change)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = describe(change);
        return RedirectToPage(new { RepId, RemoveId = (int?)null });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<RepPermissionDetailsDto> result = await ReadAccessAsync(
            api.GetRepPermissionsAsync(RepId, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Rep = result.Value;
        return Page();
    }
}

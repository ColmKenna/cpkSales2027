using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <param name="Path">The list's name in the address of the API.</param>
/// <param name="PageName">The page that shows the list.</param>
/// <param name="Singular">One type, as in "New Contact Type name".</param>
/// <param name="User">What can have a type, as in "Used by 1 contact".</param>
public sealed record TypeList(
    string Path, string PageName, string Title, string Singular, string User, string Users, string Description);

/// <summary>
///     What the pages for Location Types and Contact Types have in common. A type that nothing has can be deleted, and
///     one in use can only be archived. Both take two steps: choosing a type opens the page with a question about it,
///     and only the answer changes anything.
/// </summary>
public abstract class TypeListPageModel(HeadOfficeCustomerClient api, TypeList list) : StaffDataPageModel
{
    /// <summary>The type to ask about.</summary>
    [BindProperty(SupportsGet = true)] public int? ConfirmId { get; set; }

    // Not marked as required, because the page's other forms do not send it.
    [BindProperty, StringLength(CustomerDirectory.MaxNameLength)] public string? Name { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public TypeList List => list;

    public DirectoryTypeDto[] Types { get; private set; } = [];

    /// <summary>The unused type to ask about deleting, if one was chosen.</summary>
    public DirectoryTypeDto? ToDelete => Array.Find(Types, type => type.Id == ConfirmId && !type.IsUsed);

    /// <summary>The type in use to ask about archiving, if one was chosen.</summary>
    public DirectoryTypeDto? ToArchive =>
        Array.Find(Types, type => type.Id == ConfirmId && type is { IsUsed: true, IsArchived: false });

    public string DescribeUse(DirectoryTypeDto type) => type.UseCount switch
    {
        0 => "Not used",
        1 => $"Used by 1 {list.User}",
        var count => $"Used by {count} {list.Users}"
    };

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? await LoadAsync(cancellationToken) : BadRequest();

    public async Task<IActionResult> OnPostAddAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Name))
            ModelState.AddModelError(nameof(Name), "Enter a name.");
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<DirectoryTypeDto> result = await ReadAccessAsync(
            api.AddTypeAsync(list.Path, Name!, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(
                nameof(Name), $"Another {list.Singular} already has this name. It may be archived.");
            return await LoadAsync(cancellationToken);
        }

        return Finish(result, type => $"Added {type.Name}.");
    }

    public async Task<IActionResult> OnPostDeleteAsync(int typeId, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<DirectoryTypeDto> result = await ReadAccessAsync(
            api.DeleteTypeAsync(list.Path, typeId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = $"A {list.User} has just been given this {list.Singular}, so it was not deleted.";
            return await LoadAsync(cancellationToken);
        }

        return Finish(result, type => $"Deleted {type.Name}.");
    }

    public Task<IActionResult> OnPostArchiveAsync(int typeId, CancellationToken cancellationToken) =>
        SetArchivedAsync(typeId, true, type => $"Archived {type.Name}.", cancellationToken);

    public Task<IActionResult> OnPostUnarchiveAsync(int typeId, CancellationToken cancellationToken) =>
        SetArchivedAsync(typeId, false, type => $"{type.Name} is active again.", cancellationToken);

    private async Task<IActionResult> SetArchivedAsync(
        int typeId, bool isArchived, Func<DirectoryTypeDto, string> describe, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        return Finish(
            await ReadAccessAsync(api.SetTypeArchivedAsync(list.Path, typeId, isArchived, cancellationToken)),
            describe);
    }

    private IActionResult Finish(ApiCallResult<DirectoryTypeDto> result, Func<DirectoryTypeDto, string> describe)
    {
        if (result.Value is not { } type)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = describe(type);
        return RedirectToPage();
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<DirectoryTypeDto[]> result = await ReadAccessAsync(
            api.GetTypesAsync(list.Path, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Types = result.Value;
        return Page();
    }
}

using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Archives a category. When it holds subcategories or products, the reader either moves them first with the
///     pages for that, or archives everything at once: they choose where the products go and type the category's name.
/// </summary>
public sealed class ArchiveCategoryModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int CategoryId { get; set; }

    /// <summary>The category that the products go to.</summary>
    [BindProperty(SupportsGet = true)] public int? DestinationId { get; set; }

    /// <summary>The name to look for a destination by.</summary>
    [BindProperty(SupportsGet = true), StringLength(ProductCategory.MaxNameLength)]
    public string? Search { get; set; }

    /// <summary>The category's name, typed to confirm. Not needed for a category that holds nothing.</summary>
    [BindProperty] public string? ConfirmName { get; set; }

    /// <summary>The numbers that the page showed, sent back so that nothing else is archived or moved.</summary>
    [BindProperty] public int Subcategories { get; set; }

    [BindProperty] public int Products { get; set; }

    /// <summary>Shown by the page of the category above, which archiving leads to.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public CategoryArchiveDto Archive { get; private set; } = null!;

    /// <summary>The category's own page, which lists what can be moved first.</summary>
    public CategoryPageDto Contents { get; private set; } = null!;

    /// <summary>The categories found, or null before a search.</summary>
    public CategoryMatchesDto? Matches { get; private set; }

    public CategoryLinkDto Category => Archive.Path[^1];

    public bool IsEmpty => Archive is { Subcategories: 0, Products: 0 };

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        IActionResult page = await LoadAsync(cancellationToken);
        if (Archive is null || Contents is null)
            return page;

        // An empty category asks for no name, so one that has been filled since is refused below, not here.
        bool wasEmpty = Subcategories == 0 && Products == 0;
        if (!wasEmpty && !string.Equals(ConfirmName?.Trim(), Category.Name, StringComparison.OrdinalIgnoreCase))
        {
            ModelState.AddModelError(nameof(ConfirmName), $"Type {Category.Name} to confirm.");
            return page;
        }

        ApiCallResult<CategoryArchiveDto> result = await ReadAccessAsync(
            api.ArchiveCategoryAsync(CategoryId, DestinationId, Subcategories, Products, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage =
                "The categories or their products have changed, so nothing was archived. Check what happens below.";

            // The name was typed for the numbers shown before, so the new ones need it again.
            ConfirmName = null;
            ModelState.Clear();
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } archived)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = Describe(archived);
        return RedirectToPage("./Categories", new { categoryId = archived.Path.SkipLast(1).LastOrDefault()?.Id });
    }

    private static string Describe(CategoryArchiveDto archived)
    {
        string with = archived.Subcategories switch
        {
            0 => "",
            1 => " and 1 subcategory",
            var count => $" and {count} subcategories"
        };
        string moved = archived.Products switch
        {
            0 => "",
            1 => $" Moved 1 product to {archived.Destination[^1].Name}.",
            var count => $" Moved {count} products to {archived.Destination[^1].Name}."
        };
        return $"Archived {archived.Path[^1].Name}{with}.{moved}";
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        Task<ApiCallResult<CategoryArchiveDto>> archiveTask =
            api.PreviewCategoryArchiveAsync(CategoryId, DestinationId, cancellationToken);
        Task<ApiCallResult<CategoryPageDto>> contentsTask =
            api.GetCategoryAsync(CategoryId, afterSku: null, cancellationToken);
        Task<ApiCallResult<CategoryMatchesDto>>? matchesTask = string.IsNullOrWhiteSpace(Search)
            ? null
            : api.SearchCategoriesAsync(Search, cancellationToken);

        await (matchesTask is null
            ? Task.WhenAll(archiveTask, contentsTask)
            : Task.WhenAll(archiveTask, contentsTask, matchesTask));

        ApiCallResult<CategoryArchiveDto> archive = RecordAccess(await archiveTask);
        if (archive.Value is null)
            return StaffAccessFilter.Failure(archive.StatusCode);

        ApiCallResult<CategoryPageDto> contents = RecordAccess(await contentsTask);
        if (contents.Value is null)
            return StaffAccessFilter.Failure(contents.StatusCode);

        Archive = archive.Value;
        Contents = contents.Value;
        if (matchesTask is null)
            return Page();

        ApiCallResult<CategoryMatchesDto> matches = RecordAccess(await matchesTask);
        if (matches.Value is null)
            return StaffAccessFilter.Failure(matches.StatusCode);

        Matches = matches.Value;
        return Page();
    }
}

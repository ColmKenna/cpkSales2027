using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     The category tree, one category at a time. Without a category it shows the top of the tree, where a
///     category in any branch can be found by name.
/// </summary>
public sealed class CategoriesModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int? CategoryId { get; set; }

    /// <summary>The SKU of the last product on the page before this one.</summary>
    [BindProperty(SupportsGet = true)] public string? After { get; set; }

    [BindProperty(SupportsGet = true), StringLength(ProductCategory.MaxNameLength)]
    public string? Search { get; set; }

    [BindProperty, Required(ErrorMessage = "Enter a name."), StringLength(ProductCategory.MaxNameLength)]
    public string Name { get; set; } = string.Empty;

    [TempData] public string? StatusMessage { get; set; }

    public CategoryPageDto Category { get; private set; } = null!;

    /// <summary>The categories found, or null before a search.</summary>
    public CategoryMatchesDto? Matches { get; private set; }

    /// <summary>The category shown, or null at the top of the tree.</summary>
    public CategoryLinkDto? Current => Category.Path.LastOrDefault();

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<CategoryLinkDto> result = await ReadAccessAsync(
            api.AddCategoryAsync(Name, CategoryId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), "A category with this name already exists here.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } created)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Added {created.Name}.";
        return RedirectToPage(new { CategoryId });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<CategoryPageDto> category = await ReadAccessAsync(
            api.GetCategoryAsync(CategoryId, After, cancellationToken));
        if (category.Value is null)
            return StaffAccessFilter.Failure(category.StatusCode);

        Category = category.Value;
        if (string.IsNullOrWhiteSpace(Search))
            return Page();

        ApiCallResult<CategoryMatchesDto> matches = await ReadAccessAsync(
            api.SearchCategoriesAsync(Search, cancellationToken));
        if (matches.Value is null)
            return StaffAccessFilter.Failure(matches.StatusCode);

        Matches = matches.Value;
        return Page();
    }
}

using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     The category tree, one category at a time, where categories are added, renamed and un-archived. Without a category it
///     shows the top of the tree, where a category in any branch can be found by name. After a subcategory is
///     added, the page asks which of the category's own products belong in it.
/// </summary>
public sealed class CategoriesModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int? CategoryId { get; set; }

    /// <summary>The SKU of the last product on the page before this one.</summary>
    [BindProperty(SupportsGet = true)] public string? After { get; set; }

    [BindProperty(SupportsGet = true), StringLength(ProductCategory.MaxNameLength)]
    public string? Search { get; set; }

    /// <summary>The subcategory that was just added, to ask about moving products to.</summary>
    [BindProperty(SupportsGet = true)] public int? AddedId { get; set; }

    // Neither name is marked as required, because each form sends only its own.
    [BindProperty, StringLength(ProductCategory.MaxNameLength)] public string? Name { get; set; }

    /// <summary>What to rename the category to.</summary>
    [BindProperty, StringLength(ProductCategory.MaxNameLength)] public string? NewName { get; set; }

    /// <summary>The products ticked to move to the added subcategory.</summary>
    [BindProperty] public Guid[] ProductIds { get; set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public CategoryPageDto Category { get; private set; } = null!;

    /// <summary>The categories found, or null before a search.</summary>
    public CategoryMatchesDto? Matches { get; private set; }

    /// <summary>The category shown, or null at the top of the tree.</summary>
    public CategoryLinkDto? Current => Category.Path.LastOrDefault();

    /// <summary>The added subcategory, or null when there is no question to ask.</summary>
    public SubcategoryDto? Added =>
        Category.Products.Length > 0
            ? Array.Find(Category.Subcategories, child => child.Id == AddedId && !child.IsArchived)
            : null;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Name))
            ModelState.AddModelError(nameof(Name), "Enter a name.");
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<CategoryLinkDto> result = await ReadAccessAsync(
            api.AddCategoryAsync(Name!, CategoryId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), "A category with this name already exists here. It may be archived.");
            return await LoadAsync(cancellationToken);
        }

        if (result.StatusCode == HttpStatusCode.NotFound)
            return await ShowRefusalAsync("This category was archived, so nothing was added.", cancellationToken);

        if (result.Value is not { } created)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Added {created.Name}.";
        return CategoryId is null
            ? RedirectToPage(new { CategoryId })
            : RedirectToPage(new { CategoryId, AddedId = created.Id });
    }

    public async Task<IActionResult> OnPostRenameAsync(CancellationToken cancellationToken)
    {
        if (CategoryId is not { } categoryId)
            return BadRequest();
        if (string.IsNullOrWhiteSpace(NewName))
            ModelState.AddModelError(nameof(NewName), "Enter a name.");
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<CategoryLinkDto> result = await ReadAccessAsync(
            api.RenameCategoryAsync(categoryId, NewName!, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(NewName), "Another category here already has this name. It may be archived.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } renamed)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"The category is now called {renamed.Name}.";
        return RedirectToPage(new { CategoryId });
    }

    public async Task<IActionResult> OnPostMoveProductsAsync(CancellationToken cancellationToken)
    {
        if (CategoryId is not { } categoryId || AddedId is not { } addedId || !ModelState.IsValid)
            return BadRequest();
        if (ProductIds.Length == 0)
        {
            ModelState.AddModelError(nameof(ProductIds), "Tick at least one product to move.");
            return await LoadAsync(cancellationToken);
        }

        ApiCallResult<MovedProductsDto> result = await ReadAccessAsync(
            api.MoveProductsAsync(categoryId, addedId, ProductIds, cancellationToken));
        if (result.StatusCode == HttpStatusCode.NotFound)
            return await ShowRefusalAsync("The subcategory was archived, so nothing was moved.", cancellationToken);

        if (result.Value is not { } moved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = moved.Describe(ProductIds.Length);

        // Asks again while products are left, because the question lists only one page of them.
        return RedirectToPage(new { CategoryId, AddedId });
    }

    /// <param name="archivedId">The category to make active: the one shown, or one directly beneath it.</param>
    public async Task<IActionResult> OnPostUnarchiveAsync(int archivedId, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<CategoryLinkDto> result = await ReadAccessAsync(
            api.UnarchiveCategoryAsync(archivedId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
            return await ShowRefusalAsync(
                "Nothing was un-archived, because the category above it is archived.", cancellationToken);

        if (result.Value is not { } category)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"{category.Name} is active again.";
        return RedirectToPage(new { CategoryId });
    }

    /// <summary>Shows the page as it is now, with why nothing was changed.</summary>
    private Task<IActionResult> ShowRefusalAsync(string message, CancellationToken cancellationToken)
    {
        ErrorMessage = message;
        return LoadAsync(cancellationToken);
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        Task<ApiCallResult<CategoryPageDto>> categoryTask =
            api.GetCategoryAsync(CategoryId, After, cancellationToken);
        Task<ApiCallResult<CategoryMatchesDto>>? matchesTask = string.IsNullOrWhiteSpace(Search)
            ? null
            : api.SearchCategoriesAsync(Search, cancellationToken, includeArchived: true);

        if (matchesTask is not null)
            await Task.WhenAll(categoryTask, matchesTask);

        ApiCallResult<CategoryPageDto> category = RecordAccess(await categoryTask);
        if (category.Value is null)
            return StaffAccessFilter.Failure(category.StatusCode);

        Category = category.Value;
        NewName ??= Current?.Name;
        if (matchesTask is null)
            return Page();

        ApiCallResult<CategoryMatchesDto> matches = RecordAccess(await matchesTask);
        if (matches.Value is null)
            return StaffAccessFilter.Failure(matches.StatusCode);

        Matches = matches.Value;
        return Page();
    }
}

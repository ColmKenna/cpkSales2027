using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Moves a category with everything beneath it, in two steps: choosing a destination opens this page with what
///     would move, and only confirming it changes anything.
/// </summary>
public sealed class MoveCategoryModel(SalesAuthorizedApiClient api) : StaffDataPageModel
{
    [BindProperty(SupportsGet = true)] public int CategoryId { get; set; }

    /// <summary>The chosen parent. Ignored when the category goes to the top of the tree.</summary>
    [BindProperty(SupportsGet = true)] public int? DestinationId { get; set; }

    /// <summary>Whether the category goes to the top of the tree, where it has no parent.</summary>
    [BindProperty(SupportsGet = true)] public bool ToTop { get; set; }

    [BindProperty(SupportsGet = true), StringLength(ProductCategory.MaxNameLength)]
    public string? Search { get; set; }

    /// <summary>The numbers that the page showed, sent back so that nothing else is moved.</summary>
    [BindProperty] public int Subcategories { get; set; }

    [BindProperty] public int Products { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    /// <summary>The move to the chosen destination, or to the top of the tree before one is chosen.</summary>
    public CategoryMoveDto Move { get; private set; } = null!;

    /// <summary>The categories found, or null before a search.</summary>
    public CategoryMatchesDto? Matches { get; private set; }

    public bool HasDestination => ToTop || DestinationId is not null;

    public CategoryLinkDto Category => Move.Path[^1];

    private int? ParentId => ToTop ? null : DestinationId;

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ModelState.IsValid ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(BadRequest());

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || !HasDestination)
            return BadRequest();

        ApiCallResult<CategoryMoveDto> result = await ReadAccessAsync(
            api.MoveCategoryAsync(CategoryId, ParentId, Subcategories, Products, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ErrorMessage = "The categories or their products have changed, so nothing was moved. Check the move below.";
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } moved)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Moved {moved.Path[^1].Name} to {moved.Destination.LastOrDefault()?.Name ?? "the top level"}.";
        return RedirectToPage("./Categories", new { CategoryId });
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        Task<ApiCallResult<CategoryMoveDto>> moveTask =
            api.PreviewCategoryMoveAsync(CategoryId, ParentId, cancellationToken);
        Task<ApiCallResult<CategoryMatchesDto>>? matchesTask = string.IsNullOrWhiteSpace(Search)
            ? null
            : api.SearchCategoriesAsync(Search, cancellationToken);

        if (matchesTask is not null)
            await Task.WhenAll(moveTask, matchesTask);

        ApiCallResult<CategoryMoveDto> move = RecordAccess(await moveTask);
        if (move.Value is null)
            return StaffAccessFilter.Failure(move.StatusCode);

        Move = move.Value;
        if (matchesTask is null)
            return Page();

        ApiCallResult<CategoryMatchesDto> matches = RecordAccess(await matchesTask);
        if (matches.Value is null)
            return StaffAccessFilter.Failure(matches.StatusCode);

        Matches = matches.Value;
        return Page();
    }
}

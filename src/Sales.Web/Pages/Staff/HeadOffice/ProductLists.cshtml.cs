using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <param name="Path">The list's name in the addresses of this page and of the API.</param>
/// <param name="Singular">One entry, as in "New brand name".</param>
public sealed record ProductList(string Path, string Title, string Singular, string Description);

/// <summary>
///     The brands, suppliers, profiles and attributes that products can have, one list at a time. An entry that no
///     product has can be deleted, and one in use can only be archived. Both take two steps: choosing an entry opens
///     this page with a question about it, and only the answer changes anything.
/// </summary>
public sealed class ProductListsModel(HeadOfficeCatalogClient api) : StaffDataPageModel
{
    public static IReadOnlyList<ProductList> All { get; } =
    [
        new("brands", "Brands", "brand",
            "A product has one primary brand, and can have alternative brands besides it."),
        new("suppliers", "Suppliers", "supplier", "The company that a product is bought from."),
        new("profiles", "Profiles", "profile",
            "The kind of product that something is, such as \"Seasonal sun care\". A product has one profile."),
        new("attributes", "Attributes", "attribute",
            "Something that is true of a product, such as \"Fragrance free\". A product can have several.")
    ];

    /// <summary>The path of the list to show, or null for the first one.</summary>
    [BindProperty(SupportsGet = true)] public string? List { get; set; }

    /// <summary>The entry to ask about.</summary>
    [BindProperty(SupportsGet = true)] public int? ConfirmId { get; set; }

    // Not marked as required, because the page's other forms do not send it.
    [BindProperty, StringLength(CatalogLimits.MaxListEntryNameLength)] public string? Name { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public string? ErrorMessage { get; private set; }

    public ProductList Current { get; private set; } = All[0];

    public ProductListSummaryDto[] Items { get; private set; } = [];

    /// <summary>The unused entry to ask about deleting, if one was chosen.</summary>
    public ProductListSummaryDto? ToDelete => Array.Find(Items, item => item.Id == ConfirmId && !item.IsUsed);

    /// <summary>The entry in use to ask about archiving, if one was chosen.</summary>
    public ProductListSummaryDto? ToArchive =>
        Array.Find(Items, item => item.Id == ConfirmId && item is { IsUsed: true, IsArchived: false });

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ChooseList())
            return NotFound();
        return ModelState.IsValid ? await LoadAsync(cancellationToken) : BadRequest();
    }

    public async Task<IActionResult> OnPostAddAsync(CancellationToken cancellationToken)
    {
        if (!ChooseList())
            return NotFound();
        if (string.IsNullOrWhiteSpace(Name))
            ModelState.AddModelError(nameof(Name), "Enter a name.");
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<ProductListSummaryDto> result = await ReadAccessAsync(
            api.AddToProductListAsync(Current.Path, Name!, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), $"Another {Current.Singular} already has this name. It may be archived.");
            return await LoadAsync(cancellationToken);
        }

        return Finish(result, entry => $"Added {entry.Name}.");
    }

    public async Task<IActionResult> OnPostDeleteAsync(int entryId, CancellationToken cancellationToken)
    {
        if (!ChooseList())
            return NotFound();
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<ProductListSummaryDto> result = await ReadAccessAsync(
            api.DeleteListEntryAsync(Current.Path, entryId, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            IActionResult page = await LoadAsync(cancellationToken);
            ErrorMessage = Array.Find(Items, item => item.Id == entryId) is { IsUsed: false } unused
                ? $"{unused.Name} was not deleted, because a Specialist is or was assigned for it."
                : $"A product has just started using this {Current.Singular}, so it was not deleted.";
            return page;
        }

        return Finish(result, entry => $"Deleted {entry.Name}.");
    }

    public Task<IActionResult> OnPostArchiveAsync(int entryId, CancellationToken cancellationToken) =>
        SetArchivedAsync(entryId, true, entry => $"Archived {entry.Name}.", cancellationToken);

    public Task<IActionResult> OnPostUnarchiveAsync(int entryId, CancellationToken cancellationToken) =>
        SetArchivedAsync(entryId, false, entry => $"{entry.Name} is active again.", cancellationToken);

    private async Task<IActionResult> SetArchivedAsync(
        int entryId, bool isArchived, Func<ProductListSummaryDto, string> describe, CancellationToken cancellationToken)
    {
        if (!ChooseList())
            return NotFound();
        if (!ModelState.IsValid)
            return BadRequest();

        return Finish(
            await ReadAccessAsync(api.SetListEntryArchivedAsync(Current.Path, entryId, isArchived, cancellationToken)),
            describe);
    }

    private IActionResult Finish(
        ApiCallResult<ProductListSummaryDto> result, Func<ProductListSummaryDto, string> describe)
    {
        if (result.Value is not { } entry)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = describe(entry);
        return RedirectToPage(new { List = Current.Path });
    }

    private bool ChooseList()
    {
        if (List is null)
            return true;
        if (All.FirstOrDefault(list => list.Path == List) is not { } chosen)
            return false;

        Current = chosen;
        return true;
    }

    private async Task<IActionResult> LoadAsync(CancellationToken cancellationToken)
    {
        ApiCallResult<ProductListSummaryDto[]> result = await ReadAccessAsync(
            api.GetProductListAsync(Current.Path, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Items = result.Value;
        return Page();
    }
}

using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <param name="Path">The list's name in the addresses of this page and of the API.</param>
/// <param name="Singular">One entry, as in "New brand name".</param>
public sealed record ProductList(string Path, string Title, string Singular, string Description);

/// <summary>The brands, suppliers, profiles and attributes that products can have, one list at a time.</summary>
public sealed class ProductListsModel(SalesAuthorizedApiClient api) : StaffDataPageModel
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

    [BindProperty, StringLength(CatalogLimits.MaxListEntryNameLength)] public string? Name { get; set; }

    [TempData] public string? StatusMessage { get; set; }

    public ProductList Current { get; private set; } = All[0];

    public ProductListItemDto[] Items { get; private set; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        ChooseList() ? LoadAsync(cancellationToken) : Task.FromResult<IActionResult>(NotFound());

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ChooseList())
            return NotFound();
        if (string.IsNullOrWhiteSpace(Name))
            ModelState.AddModelError(nameof(Name), "Enter a name.");
        if (!ModelState.IsValid)
            return await LoadAsync(cancellationToken);

        ApiCallResult<ProductListItemDto> result = await ReadAccessAsync(
            api.AddToProductListAsync(Current.Path, Name!, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
        {
            ModelState.AddModelError(nameof(Name), $"Another {Current.Singular} already has this name.");
            return await LoadAsync(cancellationToken);
        }

        if (result.Value is not { } added)
            return StaffAccessFilter.Failure(result.StatusCode);

        StatusMessage = $"Added {added.Name}.";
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
        ApiCallResult<ProductListItemDto[]> result = await ReadAccessAsync(
            api.GetProductListAsync(Current.Path, cancellationToken));
        if (result.Value is null)
            return StaffAccessFilter.Failure(result.StatusCode);

        Items = result.Value;
        return Page();
    }
}

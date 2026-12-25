using System.Net;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>
///     Takes a product out of a Range, for the Remove buttons on the Range's page and on the product's. A product that
///     stays on sale through another Range is removed at once. Otherwise this page warns first.
/// </summary>
public sealed class RemoveFromRangeModel(
    HeadOfficeRangeClient ranges, HeadOfficeCatalogClient catalog) : StaffDataPageModel
{
    [FromRoute] public int RangeId { get; set; }

    [FromRoute] public Guid ProductId { get; set; }

    /// <summary>Whether the reader came from the product's page, and goes back there instead of to the Range's.</summary>
    [BindProperty(SupportsGet = true)] public bool FromProduct { get; set; }

    /// <summary>Shown by the page that the reader goes back to.</summary>
    [TempData] public string? StatusMessage { get; set; }

    public ProductDetailsDto Product { get; private set; } = null!;

    /// <summary>The Range that the product leaves.</summary>
    public ProductRangeChoiceDto Range { get; private set; } = null!;

    /// <summary>The names of the other active Ranges that the product is in.</summary>
    public string[] StaysOnSaleIn =>
        [.. Product.Ranges.Where(range => range.HasProduct && range.Id != RangeId).Select(range => range.Name)];

    public string? BackUrl => FromProduct
        ? Url.Page("./ProductDetails", new { ProductId })
        : Url.Page("./RangeDetails", new { RangeId });

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowAsync(cancellationToken);

    /// <param name="confirmed">Whether the reader has seen the warning that the product becomes unavailable.</param>
    public async Task<IActionResult> OnPostAsync(bool confirmed, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<RemovedFromRangeDto> result = await ReadAccessAsync(
            ranges.RemoveFromRangeAsync(RangeId, ProductId, confirmed, cancellationToken));
        if (result.StatusCode == HttpStatusCode.Conflict)
            return await ShowAsync(cancellationToken);
        if (result.Value is not { } removed)
            return StaffAccessFilter.Failure(result.StatusCode);

        // The product's page shows which one it is, but a Range has many.
        string name = "The product";
        if (!FromProduct)
        {
            ApiCallResult<ProductDetailsDto> product = await ReadAccessAsync(
                catalog.GetProductAsync(ProductId, cancellationToken));
            name = product.Value?.Item.Name ?? name;
        }

        StatusMessage = removed switch
        {
            { WasRemoved: false } => $"{name} is not in {removed.Name}, so nothing changed.",
            { IsUnavailable: true } => $"Removed from {removed.Name}. {name} is now Unavailable.",
            _ => $"Removed from {removed.Name}. {name} stays on sale in another Range."
        };
        return Redirect(BackUrl!);
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest();

        ApiCallResult<ProductDetailsDto> result = await ReadAccessAsync(
            catalog.GetProductAsync(ProductId, cancellationToken));
        if (result.Value is not { } product)
            return StaffAccessFilter.Failure(result.StatusCode);
        if (Array.Find(product.Ranges, range => range.Id == RangeId) is not { } range)
            return NotFound();

        // Someone else removed it first, or the reader came back to this page afterwards.
        if (!range.HasProduct)
        {
            StatusMessage = $"{product.Item.Name} is not in {range.Name}.";
            return Redirect(BackUrl!);
        }

        Product = product;
        Range = range;
        return Page();
    }
}

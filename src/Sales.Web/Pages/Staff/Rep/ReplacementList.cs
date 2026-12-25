using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What _Replacements shows beneath a product that is not Active: what replaces it, ready to order.</summary>
/// <param name="Product">The product that is replaced.</param>
/// <param name="FindQuantity">Says how much of a product is on the order, or null when it is not there.</param>
/// <param name="OrderUrl">Makes the address that opens the quantity popover for a replacement.</param>
public sealed record ReplacementList(
    RepProductDto Product, Func<Guid, string?> FindQuantity, Func<Guid, string?> OrderUrl)
{
    /// <summary>The id of the list on the page, for a page that comes back to it.</summary>
    public string? Id { get; init; }

    public string? CssClass { get; init; }

    /// <summary>Gives the price to show for a replacement. It is for the product alone unless the page says otherwise.</summary>
    public Func<RepProductDto, LinePrice> FindPrice { get; init; } = product => new LinePrice(product);

    /// <summary>Whether opening the popover sends the form that the list is in.</summary>
    public bool IsInForm { get; init; }

    /// <summary>Whether the product is a replacement itself, so that the list belongs to another one.</summary>
    public bool IsNested { get; private init; }

    /// <summary>
    ///     What replaces one of these that cannot be ordered either. Choosing from it still replaces the first product.
    /// </summary>
    internal ReplacementList Under(RepProductDto replacement) =>
        this with { Product = replacement, Id = null, CssClass = null, IsNested = true };
}

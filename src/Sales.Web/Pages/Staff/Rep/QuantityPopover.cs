using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What the popover that asks for an order quantity shows. The page around it has the form and buttons.</summary>
/// <param name="Stock">What was recorded about the product's stock, or null when nothing was.</param>
/// <param name="Quantity">The text in the box, which is empty for a product that is not on the order.</param>
/// <param name="Replaces">The product that the rep orders this one instead of, if any.</param>
/// <param name="PriceKind">Which price the product has here, or null for <see cref="RepProductDto.PriceKind" />.</param>
public sealed record QuantityPopover(
    RepProductDto Product, string? Stock, string? Quantity, RepProductDto? Replaces = null, string? PriceKind = null)
{
    /// <summary>The id of the box.</summary>
    public string FieldId { get; init; } = $"order-{Product.Id}";

    /// <summary>The name of the box, and of the page property that receives it.</summary>
    public const string FieldName = "OrderQuantity";

    /// <summary>The name of the hidden field with the unit that the rep saw, and of the page property that receives it.</summary>
    public const string UnitFieldName = "OrderUnit";
}

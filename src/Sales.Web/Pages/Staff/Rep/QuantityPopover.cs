using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What the popover that asks for an order quantity shows. The page around it has the form and buttons.</summary>
/// <param name="Stock">What was recorded about the product's stock, or null when nothing was.</param>
/// <param name="Quantity">The text in the box, which is empty for a product that is not on the order.</param>
public sealed record QuantityPopover(RepProductDto Product, string? Stock, string? Quantity)
{
    /// <summary>The name of the box, and of the page property that receives it.</summary>
    public const string FieldName = "OrderQuantity";

    /// <summary>The name of the hidden field with the unit that the rep saw, and of the page property that receives it.</summary>
    public const string UnitFieldName = "OrderUnit";
}

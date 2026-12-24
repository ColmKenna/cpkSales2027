using System.Globalization;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What the popover that asks for an order quantity shows. The page around it has the form and buttons.</summary>
/// <param name="Stock">What was recorded about the product's stock, or null when nothing was.</param>
/// <param name="Quantity">The text in the box, which is empty for a product that is not on the order.</param>
public sealed record QuantityPopover(RepProductDto Product, string? Stock, string? Quantity)
{
    /// <summary>The name of the box, and of the page property that receives it.</summary>
    public const string FieldName = "OrderQuantity";

    // Products are sold in whole units, so counts and quantities are whole numbers.
    internal static int? ReadWholeNumber(string? text) =>
        int.TryParse(text, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
            CultureInfo.InvariantCulture, out int number)
            ? number
            : null;

    /// <summary>Reads a quantity that can be ordered. When there is none, the problem says why.</summary>
    internal static int? ReadQuantity(string? text, out string? problem)
    {
        int? quantity = ReadWholeNumber(text);
        problem = quantity is null or < 1 ? "Enter a whole number, 1 or more"
            : quantity > CallLimits.MaxOrderQuantity ? $"Enter {CallLimits.MaxOrderQuantity} or less"
            : null;
        return problem is null ? quantity : null;
    }
}

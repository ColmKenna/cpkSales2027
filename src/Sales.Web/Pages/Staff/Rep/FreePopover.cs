using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What the popover shows for giving a product free of charge.</summary>
/// <param name="Most">The most that this order can have of it now.</param>
/// <param name="Quantity">What is on the order already, or what the rep typed, as text.</param>
/// <param name="IsOnOrder">Whether the order has some of it free of charge already.</param>
public sealed record FreePopover(RepProductDto Product, decimal Most, string? Quantity, bool IsOnOrder)
{
    public string MostText => Units.Describe(Most, Product.Measure.Unit);

    /// <summary>Says why a quantity cannot be given, or returns null when it can.</summary>
    internal string? FindProblem(decimal? quantity) =>
        Product.Measure.FindProblem(quantity) ?? (quantity > Most ? $"Enter {MostText} or less" : null);
}

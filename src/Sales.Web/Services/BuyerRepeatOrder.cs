namespace Sales.Web.Services;

/// <summary>A product that was bought on an earlier order, as it is now.</summary>
/// <param name="Product">Null when it is not offered online any more.</param>
/// <param name="Quantity">What was ordered then, in <paramref name="Unit" />.</param>
/// <param name="UnitPrice">Today's price for the quantity. Null when that quantity can't be ordered now.</param>
public sealed record RepeatLine(Guid ProductId, BuyerProduct? Product, decimal Quantity, string Unit, decimal? UnitPrice)
{
    public string Name => Product?.Name ?? "Product not offered online";

    public string QuantityText => Units.Describe(Quantity, Unit);

    /// <summary>Why the product can't be ordered as it was then.</summary>
    public string ProblemText => Product is null ? "You can't order this online any more."
        : Product.IsOrderable ? $"This is now sold {Product.Measure.RuleText}. Enter the quantity again."
        : Product.Status;
}

/// <summary>What a customer can order again from an earlier order.</summary>
public sealed record RepeatOrder(
    int Id, int LocationId, string Location, string Town, DateTimeOffset PlacedAt, RepeatLine[] Lines);

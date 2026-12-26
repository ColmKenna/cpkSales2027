namespace Sales.Web.Services;

/// <summary>A quantity from which a line has another price, or the same price for another reason.</summary>
/// <param name="From">The smallest quantity that has it.</param>
/// <param name="Price">The price of one unit.</param>
/// <param name="SourceText">What gives the price, as <see cref="PriceBreakdown.SourceText" /> says it.</param>
public sealed record PriceStart(decimal From, decimal Price, string SourceText)
{
    /// <summary>
    ///     Every price that a line with this product can have, smallest quantity first. The first one starts at the least
    ///     that can be ordered, and each holds until the next one starts.
    /// </summary>
    /// <param name="overridePrice">The lower price that the rep gave, or null.</param>
    public static PriceStart[] ListFor(RepProductDto product, decimal? overridePrice = null)
    {
        decimal minimum = product.Measure.Minimum;
        List<PriceStart> starts = [Read(minimum)];

        // A break that doesn't win can still be the next best price, so every break counts here.
        foreach (PriceStepDto step in product.AllBreaks.Where(step => step.FromQuantity > minimum))
        {
            PriceStart next = Read(step.FromQuantity);
            if (next != starts[^1] with { From = next.From })
                starts.Add(next);
        }

        return [.. starts];

        PriceStart Read(decimal quantity)
        {
            PriceBreakdown breakdown = PriceBreakdown.For(product, quantity, overridePrice);
            return new PriceStart(quantity, breakdown.Winner.Price, breakdown.SourceText);
        }
    }

    /// <summary>The one for a quantity. Without one that can be ordered, it is for the least that can be.</summary>
    public static PriceStart Find(PriceStart[] starts, RepProductDto product, decimal? quantity) =>
        quantity is { } entered && product.Measure.FindProblem(entered) is null
            ? starts.Last(start => start.From <= entered)
            : starts[0];
}

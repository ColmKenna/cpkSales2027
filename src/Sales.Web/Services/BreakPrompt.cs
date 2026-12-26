namespace Sales.Web.Services;

/// <summary>Says what a line would gain by reaching the next quantity break.</summary>
/// <param name="From">The smallest quantity that is close enough to the break.</param>
/// <param name="Below">The quantity where the break starts, which no longer has this prompt.</param>
/// <param name="Target">The least that can be ordered with the break's price. It follows the product's step.</param>
/// <param name="Price">The price of one unit at the target.</param>
/// <param name="Saving">What the target costs less than it would at the price before the break.</param>
public sealed record BreakPrompt(decimal From, decimal Below, decimal Target, decimal Price, decimal Saving, string Unit)
{
    /// <summary>A break is within reach from this share of its target, so that no prompt asks for more than double.</summary>
    private const decimal Reach = 0.5m;

    /// <summary>How much more the line needs, such as "2" or "0.5 kg".</summary>
    public string MoreText(decimal quantity) => Units.Describe(Target - quantity, Unit);

    /// <summary>What follows <see cref="MoreText" />, such as "more for €2.00 each — save €4.00 on 10".</summary>
    /// <param name="isInOffer">
    ///     Whether an offer uses the line. The customer then pays less than the line's price already, and the break can
    ///     change the offer, so no saving is promised.
    /// </param>
    public string OfferText(bool isInOffer) => $"more for {Units.RateText(Price, Unit)}" +
        (isInOffer ? null : $" — save {Saving:C} on {Units.Describe(Target, Unit)}");

    /// <summary>
    ///     Every prompt that a line with this product can have, smallest quantity first. At most one of them is for
    ///     any quantity. A product that cannot be ordered has none, and neither has a break that needs more than is left.
    /// </summary>
    public static BreakPrompt[] ListFor(RepProductDto product)
    {
        if (!product.IsOrderable)
            return [];

        List<BreakPrompt> prompts = [];
        decimal start = product.Measure.Minimum, current = product.UnitPrice;
        foreach (PriceStepDto step in product.Breaks)
        {
            decimal target = FirstThatFits(step.FromQuantity, product.Measure);

            // Where steps are large, the target can reach a later break as well.
            decimal price = product.Breaks.Last(reached => reached.FromQuantity <= target).Price;
            decimal saving = Quantities.Cost(target, current) - Quantities.Cost(target, price);
            if (saving > 0m && target <= CallLimits.MaxOrderQuantity && !(target > product.RunOutRemaining))
                prompts.Add(new BreakPrompt(
                    Math.Max(start, target * Reach), step.FromQuantity, target, price, saving, product.Measure.Unit));
            start = step.FromQuantity;
            current = step.Price;
        }

        return [.. prompts];
    }

    /// <summary>The prompt for a quantity, or null when no break is within reach or the quantity cannot be ordered.</summary>
    public static BreakPrompt? Find(RepProductDto product, decimal quantity) =>
        product.Measure.FindProblem(quantity) is null
            ? Array.Find(ListFor(product), prompt => prompt.From <= quantity && quantity < prompt.Below)
            : null;

    private static decimal FirstThatFits(decimal quantity, MeasureDto measure) =>
        measure.Minimum + Math.Max(0m, Math.Ceiling((quantity - measure.Minimum) / measure.Step)) * measure.Step;
}

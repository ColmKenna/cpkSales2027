namespace Sales.Web.Services;

/// <summary>A price that a line could have.</summary>
/// <param name="Name">What gives the price, such as "base price", "Tier A" or "quantity break 10+".</param>
/// <param name="ComparedName">What it is called when another price beats it, such as "your tier price".</param>
/// <param name="Needs">The quantity that the line is short of, such as "10 or more". Null when the price applies.</param>
public sealed record PriceCandidate(string Name, string ComparedName, decimal Price, string? Needs = null)
{
    /// <summary><see cref="Name" /> as it begins a row.</summary>
    public string Title => char.ToUpperInvariant(Name[0]) + Name[1..];
}

/// <summary>Why a line has its price: every price that it could have, and which of them is the lowest.</summary>
/// <param name="Candidates">
///     The Base Price, then the Customer's Price Tiers, then the quantity breaks, then the rep's Price Override if there is
///     one.
/// </param>
/// <param name="Winner">The price that the line has. The first one listed wins a tie.</param>
/// <param name="RunnerUp">The next lowest price that applies, or null when every other one is the same or there is none.</param>
public sealed record PriceBreakdown(PriceCandidate[] Candidates, PriceCandidate Winner, PriceCandidate? RunnerUp)
{
    /// <summary>What gives the price, such as "Tier A (better than the base price €12.00)".</summary>
    public string SourceText
    {
        get
        {
            if (RunnerUp is null)
                return Winner.Name;

            // When one tier beats another, "your tier price" could be either.
            string compared = RunnerUp.ComparedName == Winner.ComparedName
                ? $"the {RunnerUp.Name} price"
                : RunnerUp.ComparedName;
            return $"{Winner.Name} (better than {compared} {RunnerUp.Price:C})";
        }
    }

    /// <summary>Explains the price of one unit on a line with this quantity.</summary>
    /// <param name="overridePrice">The lower price that the rep gave, or null.</param>
    public static PriceBreakdown For(RepProductDto product, decimal quantity, decimal? overridePrice = null)
    {
        string unit = product.Measure.Unit;
        PriceCandidate[] candidates =
        [
            new("base price", "the base price", product.BasePrice),
            .. product.TierPrices.Select(tier => new PriceCandidate(tier.TierName, "your tier price", tier.Price)),
            .. product.AllBreaks.Select(step =>
            {
                string from = Units.BreakQuantityText(step.FromQuantity, unit);
                return new PriceCandidate(
                    $"quantity break {from}",
                    $"the {from} price",
                    step.Price,
                    step.FromQuantity <= quantity ? null : $"{Units.Describe(step.FromQuantity, unit)} or more");
            }),
            .. overridePrice is { } price
                ? [new PriceCandidate("your Price Override", "your Price Override", price)]
                : Array.Empty<PriceCandidate>()
        ];

        // Sorting keeps the order of equal prices, so the first one listed comes first here too.
        PriceCandidate[] applying = [.. candidates.Where(price => price.Needs is null).OrderBy(price => price.Price)];
        return new PriceBreakdown(
            candidates, applying[0], Array.Find(applying, price => price.Price > applying[0].Price));
    }
}

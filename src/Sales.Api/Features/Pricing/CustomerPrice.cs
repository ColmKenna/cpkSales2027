namespace Sales.Api.Features.Pricing;

/// <summary>What one of a customer's tiers asks for a product. It can be the base price, or even more.</summary>
internal sealed record TierCandidate(string TierName, decimal Price);

/// <summary>
///     What one of a product costs a customer: the lowest of its base price and the price in each tier. A larger quantity
///     can cost less for each, with a <see cref="QuantityBreak" />.
/// </summary>
/// <param name="TierName">The tier that gives the price, or null when no tier is below the base price.</param>
/// <param name="Candidates">What each of the customer's tiers asks, lowest first.</param>
internal sealed record CustomerPrice(decimal Price, string? TierName, IReadOnlyList<TierCandidate> Candidates)
{
    public static CustomerPrice Choose(decimal basePrice, IEnumerable<TierCandidate> tiers)
    {
        // Every tier starts from the base price, so discounts are never added together.
        TierCandidate[] candidates =
            [.. tiers.OrderBy(tier => tier.Price).ThenBy(tier => tier.TierName, StringComparer.OrdinalIgnoreCase)];
        return candidates is [{ } lowest, ..] && lowest.Price < basePrice
            ? new CustomerPrice(lowest.Price, lowest.TierName, candidates)
            : new CustomerPrice(basePrice, null, candidates);
    }
}

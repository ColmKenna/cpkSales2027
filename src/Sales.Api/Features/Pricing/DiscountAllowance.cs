namespace Sales.Api.Features.Pricing;

/// <summary>
///     How far a rep may lower a price by themselves: a % off the best price that a line has without it, which a Sales
///     Manager sets for each rep.
/// </summary>
internal static class DiscountAllowance
{
    /// <summary>
    ///     The lowest price that a rep may give, in whole cents. It is rounded up, so that the discount is never more than
    ///     the allowance, and nothing is ever free.
    /// </summary>
    public static decimal FloorFor(decimal price, decimal percent) =>
        Math.Max(0.01m, Math.Ceiling(price * (100m - percent)) / 100m);
}

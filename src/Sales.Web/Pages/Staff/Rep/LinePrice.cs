using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What _LinePrice shows: a price with its source, which opens every price that it was chosen from.</summary>
/// <param name="Line">How much is ordered, or null for a product by itself.</param>
/// <param name="Total">What the line costs, where the page shows that.</param>
/// <param name="Override">The lower price that the rep gave on the line, or null.</param>
public sealed record LinePrice(RepProductDto Product, decimal? Line = null, decimal? Total = null, decimal? Override = null)
{
    /// <summary>A product by itself has the price for the least that can be ordered.</summary>
    public PriceBreakdown Breakdown { get; } = PriceBreakdown.For(Product, Line ?? Product.Measure.Minimum, Override);

    /// <summary>
    ///     Shown instead of the breakdown for a line on a submitted order, whose price no longer follows today's. Null for
    ///     every other price.
    /// </summary>
    public string? FixedText { get; init; }

    /// <summary>The order's offers that use the line. They count for the whole order and leave this price as it is.</summary>
    public LineOfferNote[] Offers { get; init; } = [];

    public bool IsInOffer => Offers.Length > 0;
}

/// <summary>Says that an offer uses a line.</summary>
/// <param name="Text">Such as "Offer: Summer, on 10 of 12".</param>
/// <param name="Terms">What the offer is, or null when the page cannot tell.</param>
public sealed record LineOfferNote(string Text, PromotionTermsDto? Terms);

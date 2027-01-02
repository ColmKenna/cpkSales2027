namespace Sales.Web.Pages.Staff.Rep;

/// <summary>What _DraftOffers shows: the offers that an order earns now, and those that it is close to.</summary>
/// <param name="ProductUrl">Makes the address that opens the quantity popover for a product that an offer needs.</param>
public sealed record OfferSummary(
    DraftOrderOfferDto[] Offers, OfferWithinReachDto[] WithinReach, Func<MissingProductDto, string?> ProductUrl)
{
    /// <summary>What to say about the offers that the latest change took away.</summary>
    public string[] Lost { get; init; } = [];

    /// <summary>Whether opening the popover sends the form that the summary is in.</summary>
    public bool IsInForm { get; init; }

    public bool IsEmpty => Offers.Length == 0 && WithinReach.Length == 0 && Lost.Length == 0;

    /// <summary>What the customer saves with all the offers that apply.</summary>
    public decimal Savings => Offers.Sum(offer => offer.Saving ?? 0m);
}

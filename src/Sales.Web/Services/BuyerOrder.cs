using System.Globalization;

namespace Sales.Web.Services;

/// <param name="Product">Null when it is not offered online any more. The order can't be placed with it.</param>
/// <param name="UnitPrice">Today's price for the quantity, or null without a product.</param>
/// <param name="NeedsNewQuantity">Whether how the product is sold changed, so that the order can't be placed as it is.</param>
/// <param name="IsReward">Whether offers give it free. It follows from the other lines.</param>
public sealed record BuyerOrderLine(
    Guid ProductId,
    BuyerProduct? Product,
    decimal Quantity,
    string Unit,
    decimal? UnitPrice,
    bool NeedsNewQuantity,
    bool IsReward,
    LineOfferDto[] Offers)
{
    /// <summary>Whether our sales rep gave it free of charge. Only an order that a rep took has any.</summary>
    public bool IsFree { get; init; }

    /// <summary>What was sent of it, earliest first, with one entry for each day.</summary>
    public LineDespatchDto[] Sent { get; init; } = [];

    /// <summary>How much was not sent yet.</summary>
    public decimal Outstanding => Quantity - Sent.Sum(day => day.Quantity);

    public string QuantityText => Units.Describe(Quantity, Unit);

    /// <summary>
    ///     What the line costs, or null when today's price is for another unit than the quantity. A placed order has a fixed
    ///     price also for a product that is not offered online any more.
    /// </summary>
    public decimal? Total => UnitPrice is { } price && (Product is null || Product.Measure.Unit == Unit)
        ? Quantities.Cost(Quantity, price)
        : null;

    /// <summary>Why the order can't be placed with this line, or null when it can.</summary>
    public string? Problem => IsReward ? null
        : Product is null ? "This product is no longer available. Remove it to place your order."
        : !Product.IsOrderable ? "You can't order this now. Remove it to place your order."
        : NeedsNewQuantity ? $"This is now sold {Product.Measure.RuleText}. Enter the quantity again."
        : null;

    /// <summary>What to gain by ordering a little more, or null.</summary>
    internal BreakPrompt? Prompt => Total is null || IsReward || Product is null ? null : BreakPrompt.Find(Product.Priced, Quantity);
}

/// <summary>The order that a buyer is building for a location. Id is null until it has a product.</summary>
/// <param name="CutOffAt">When it is processed if they place it now.</param>
public sealed record BuyerOrder(
    int? Id, DateTimeOffset CutOffAt, BuyerOrderLine[] Lines, DraftOrderOfferDto[] Offers, OfferWithinReachDto[] WithinReach)
{
    /// <summary>What was ordered at a price, without what offers or a rep give free.</summary>
    public BuyerOrderLine[] OwnLines => [.. Lines.Where(line => line is { IsReward: false, IsFree: false })];

    public DraftOrderOfferDto[] AppliedOffers => [.. Offers.Where(offer => offer.Quantity > 0m)];

    public decimal Discount => Offers.Sum(offer => offer.Discount);

    public decimal Total => Lines.Sum(line => line.Total ?? 0m) - Discount;

    public bool CanPlace => OwnLines.Length > 0 && Array.TrueForAll(OwnLines, line => line.Problem is null);

    /// <summary>Such as "24 Dec at 17:00".</summary>
    public string CutOffText => DescribeCutOff(CutOffAt);

    public string CountText =>
        Lines.Where(line => !line.IsReward).Select(line => line.ProductId).Distinct().Count() is var count && count == 1
            ? "1 product"
            : $"{count} products";

    public BuyerOrderLine? Find(Guid productId) => Array.Find(OwnLines, line => line.ProductId == productId);

    /// <summary>Names the offers that use a line, such as "Offer: Summer, on 10 of 12".</summary>
    public IEnumerable<string> DescribeOffers(BuyerOrderLine line) => line.Offers.Select(used =>
    {
        string text = $"Offer: {Array.Find(Offers, offer => offer.PromotionId == used.PromotionId)?.Name}";
        return used.Quantity < line.Quantity ? $"{text}, on {Units.Format(used.Quantity)} of {line.QuantityText}" : text;
    });

    internal static string DescribeCutOff(DateTimeOffset at) => at.ToString("d MMM 'at' HH:mm", CultureInfo.InvariantCulture);
}

internal sealed record PlacedOrder(int Id, DateTimeOffset CutOffAt);

using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Prices;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Orders;

/// <summary>
///     An Order that a rep takes on this tablet. While it is in progress it costs what the latest snapshot says. Once the
///     rep has saved it, its prices and offers are agreed with the customer, and no Sync changes them.
/// </summary>
public sealed class CapturedOrder : CapturedWork
{
    /// <summary>The Call on this tablet that it was taken on, or null.</summary>
    public Guid? CallId { get; init; }

    /// <summary>What the rep entered.</summary>
    public List<QuotedLine> Lines { get; init; } = [];

    /// <summary>What the rep ordered instead of other products.</summary>
    public List<SnapshotReplacement> Replaced { get; init; } = [];

    /// <summary>Whether it needs Head Office's attention.</summary>
    public bool IsFlagged { get; set; }

    public string? FlagNote { get; set; }

    /// <summary>When it was last priced, by the snapshot of <see cref="CapturedWork.SnapshotId" />.</summary>
    public DateTimeOffset? PricedAt { get; set; }

    /// <summary>What it came to then. Null while something on it has to change first.</summary>
    public AgreedOrder? Agreed { get; set; }

    /// <summary>
    ///     The snapshot that the tablet had when it sent this. That one does not know yet what the Order gives free of
    ///     charge.
    /// </summary>
    public Guid? SentDuring { get; set; }

    /// <summary>When the server accepts it, or null until it was sent.</summary>
    public DateTimeOffset? CutOffAt { get; set; }

    /// <summary>The products that the server said it will take off then.</summary>
    public Guid[] OffSaleIds { get; set; } = [];

    [JsonIgnore] public override string Title => Agreed is null ? "Order" : $"Order for {Agreed.Total:C}";
    [JsonIgnore] public override string Kind => "Order";
    [JsonIgnore] public override string Page => $"orders/{Id}";
    [JsonIgnore] internal override string WebsitePage => $"rep/locations/{LocationId}/orders/{ServerId}/details";

    /// <summary>How much it gives free of charge, as far as the rep has entered that.</summary>
    [JsonIgnore] internal decimal Free => Lines.Where(line => line.IsFree).Sum(line => line.Amount ?? 0m);

    internal override (string Path, JsonContent Content) ToRequest() =>
        ("captured-orders", JsonContent.Create(OrderUpload.Of(this), TabletJson.Default.OrderUpload));

    internal override void Accept(SentWork sent)
    {
        base.Accept(sent);
        (CutOffAt, OffSaleIds) = (sent.CutOffAt, sent.OffSaleIds);
    }

    /// <summary>Notes that a product is ordered instead of another one.</summary>
    internal void Replace(Guid productId, Guid replacementId)
    {
        var link = new SnapshotReplacement(productId, replacementId);
        if (!Replaced.Contains(link))
            Replaced.Add(link);
    }

    /// <summary>Whether a product that is on the Order is there instead of this one.</summary>
    internal bool IsReplaced(Guid productId) => Replaced.Exists(link =>
        link.ProductId == productId && Lines.Exists(line => line.ProductId == link.ReplacementId));

    /// <summary>What keeps the flag from being saved, or null.</summary>
    internal string? FindNoteProblem() => IsFlagged && FlagNote?.Trim().Length > CallLimits.MaxOrderFlagNoteLength
        ? $"Enter up to {CallLimits.MaxOrderFlagNoteLength} characters."
        : null;
}

/// <summary>What an Order came to, to show it and to send it, whatever happens to its products and offers later.</summary>
/// <param name="Lines">Those that the rep entered, and those that offers give free.</param>
/// <param name="Offers">Those that apply.</param>
/// <param name="Total">Without tax.</param>
public sealed record AgreedOrder(AgreedLine[] Lines, AgreedOffer[] Offers, decimal Total)
{
    internal static AgreedOrder Of(PricedOrder order) => new(
        [
            .. order.Lines.Select(line => new AgreedLine(
                line.ProductId,
                line.Product!.Name,
                line.Product.Sku,
                line.Quantity,
                line.Unit,
                line.UnitPrice!.Value,
                line.IsFree,
                line.IsReward)
            {
                Override = line.Override, IsOverrideUsed = line.ActiveOverride?.Price < line.ResolvedPrice
            })
        ],
        [
            .. order.Offers.Where(offer => offer.Quantity > 0m).Select(offer => new AgreedOffer(
                offer.PromotionId, offer.Name, offer.GetsText, offer.Quantity, offer.Discount))
        ],
        order.Total);

    /// <summary>Whether another one has the same lines at the same prices, with the same offers.</summary>
    internal bool IsSameAs(AgreedOrder? other) =>
        other is not null && Total == other.Total && Lines.SequenceEqual(other.Lines) && Offers.SequenceEqual(other.Offers);
}

public sealed record AgreedLine(
    Guid ProductId,
    string Name,
    string Sku,
    decimal Quantity,
    string Unit,
    decimal UnitPrice,
    bool IsFree,
    bool IsReward)
{
    /// <summary>The lower price that the rep gave, or null.</summary>
    public PriceOverrideDto? Override { get; init; }

    /// <summary>Whether the line has that price. An offer or a quantity break can be better.</summary>
    public bool IsOverrideUsed { get; init; }

    /// <summary>Such as "12 at €8.00 each" or "2 free with an offer".</summary>
    [JsonIgnore]
    public string Text => Units.Describe(Quantity, Unit) +
        (IsReward ? " free with an offer" : IsFree ? " free of charge" : $" at {Units.RateText(UnitPrice, Unit)}");

    [JsonIgnore] public decimal Total => Quantities.Cost(Quantity, UnitPrice);
}

/// <param name="GetsText">What the customer gets with it, or null.</param>
/// <param name="Quantity">How much of the reward, or how many sets.</param>
/// <param name="Discount">What it takes off the total. Zero for a free reward.</param>
public sealed record AgreedOffer(int PromotionId, string? Name, string? GetsText, decimal Quantity, decimal Discount);

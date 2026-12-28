using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.Orders;

/// <summary>An Order as the server takes it.</summary>
/// <param name="CallSubmissionId">The id that its Call was sent with, or null.</param>
/// <param name="Lines">Without what offers give free, which the server works out by itself.</param>
internal sealed record OrderUpload(
    Guid SubmissionId,
    Capture Captured,
    Guid? CallSubmissionId,
    OrderUpload.Line[] Lines,
    OrderUpload.Offer[] Offers,
    SnapshotReplacement[] Replaced,
    bool IsFlagged,
    string? FlagNote)
{
    /// <param name="UnitPrice">What one costs the customer.</param>
    /// <param name="Override">The lower price that the rep gave, also when something else is better.</param>
    internal sealed record Line(
        Guid ProductId, decimal Quantity, string Unit, decimal UnitPrice, bool IsFree, PriceOverrideDto? Override);

    internal sealed record Offer(int PromotionId, decimal Quantity, decimal Discount);

    public static OrderUpload Of(CapturedOrder order) => new(
        order.Id,
        new Capture(order.SnapshotId, order.PricedAt!.Value),
        order.CallId,
        [
            .. order.Agreed!.Lines.Where(line => !line.IsReward).Select(line => new Line(
                line.ProductId, line.Quantity, line.Unit, line.UnitPrice, line.IsFree, line.Override))
        ],
        [.. order.Agreed.Offers.Select(offer => new Offer(offer.PromotionId, offer.Quantity, offer.Discount))],
        [.. order.Replaced.Where(link => order.Lines.Exists(line => line.ProductId == link.ReplacementId))],
        order.IsFlagged,
        order.IsFlagged ? order.FlagNote : null);
}

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.SelfService;

/// <summary>What one branch would order now.</summary>
internal sealed record BranchOrderReview(int BranchId, BuyerOrder Order);

/// <summary>An order for several branches as a buyer reviews it, with the prices and offers of each branch.</summary>
/// <param name="Seen">
///     Stands for everything in Branches. Placing the order sends it back, and is refused when it would be another one by
///     then.
/// </param>
/// <param name="Branches">Those that get anything.</param>
internal sealed record SplitReview(
    int Id, string Seen, DateTimeOffset CutOffAt, IReadOnlyList<BranchOrderReview> Branches);

/// <summary>An order that was placed together with those for other branches.</summary>
internal sealed record PlacedBranchOrder(int Id, string Branch, string Town);

/// <param name="Id">The id that the order for several branches had.</param>
internal sealed record PlacedSplit(
    int Id, DateTimeOffset CutOffAt, IReadOnlyList<PlacedBranchOrder> Orders, CompanyContact Contact);

/// <summary>
///     Prices and places the order that a buyer built for several branches, which <see cref="MultiBranchOrderStore" />
///     keeps. Every branch gets an order of its own, and either all of them are placed or none. What the buyer has in
///     progress for one of the branches by itself stays as it is.
/// </summary>
internal sealed class BuyerBranchOrderStore(
    OrderingDbContext db,
    MultiBranchOrderStore orders,
    DraftOrderStore drafts,
    OrderCutOff cutOff,
    IOptions<OnlineOrderOptions> options,
    TimeProvider clock)
{
    /// <summary>Review is null unless Status is Done.</summary>
    public async Task<(MultiBranchStatus Status, SplitReview? Review)> ReviewAsync(
        int masterLocationId, CustomerAccess buyer, CancellationToken cancellationToken = default)
    {
        (MultiBranchStatus status, int orderId, IReadOnlyList<LocationOrder>? split) =
            await orders.PreviewSplitAsync(masterLocationId, OrderTaker.From(buyer), cancellationToken);
        if (split is null)
            return (status, null);

        // Read one by one, because a chain has a few dozen branches at most.
        List<BranchOrderReview> branches = [];
        var seen = new StringBuilder();
        var prices = await drafts.ReadBranchesAsync(split, cancellationToken);
        foreach (LocationOrder order in split)
        {
            BuyerOrder priced = BuyerOrder.From(await drafts.PreviewAsync(order, buyer, prices[order.LocationId], cancellationToken));
            branches.Add(new BranchOrderReview(order.LocationId, priced));
            Append(
                seen,
                order.LocationId,
                priced.Lines.Where(line => !line.IsReward)
                    .Select(line => new ReviewedLine(line.ProductId, line.Quantity, line.UnitPrice ?? 0m)),
                priced.Offers.Where(offer => offer.Quantity > 0m)
                    .Select(offer => new ReviewedOffer(offer.PromotionId, offer.Quantity, offer.Discount)));
        }

        return (MultiBranchStatus.Done, new SplitReview(
            orderId, Hash(seen), BusinessCalendar.ToLocal(cutOff.NextAfter(clock.GetUtcNow())), branches));
    }

    /// <summary>
    ///     Places an order for each branch that gets anything, provided that all of them are what the buyer reviewed.
    ///     Placing the same order again changes nothing.
    /// </summary>
    /// <param name="seen">From the <see cref="SplitReview" />.</param>
    public async Task<MultiBranchStatus> PlaceAsync(
        int masterLocationId, CustomerAccess buyer, int orderId, string seen, CancellationToken cancellationToken = default)
    {
        OrderTaker taker = OrderTaker.From(buyer);
        MultiBranchStatus status = await orders.FinishAsync(
            masterLocationId,
            taker,
            orderId,
            (_, _) => true,
            async split =>
            {
                var now = new StringBuilder();
                var prices = await drafts.ReadBranchesAsync(split, cancellationToken);
                foreach (LocationOrder order in split)
                {
                    DraftOrderStatus result = await drafts.FixPricedAsync(order, taker, prices[order.LocationId].Products, (lines, offers) =>
                    {
                        Append(now, order.LocationId, lines, offers);
                        return true;
                    }, cancellationToken);
                    if (result != DraftOrderStatus.Done)
                        return result == DraftOrderStatus.ProductUnavailable
                            ? MultiBranchStatus.ProductUnavailable
                            : MultiBranchStatus.Changed;
                }

                return Hash(now) == seen ? MultiBranchStatus.Done : MultiBranchStatus.Changed;
            },
            cancellationToken);
        return status == MultiBranchStatus.Closed &&
            await Placed(masterLocationId, buyer, orderId).AnyAsync(cancellationToken)
                ? MultiBranchStatus.Done
                : status;
    }

    /// <summary>Finds the orders that a buyer placed together. Null when there are none.</summary>
    public async Task<PlacedSplit?> FindPlacedAsync(
        int masterLocationId, CustomerAccess buyer, int orderId, CancellationToken cancellationToken = default)
    {
        IQueryable<LocationOrder> placed = Placed(masterLocationId, buyer, orderId);
        if (await placed.Select(order => order.SubmittedAtUtc).FirstOrDefaultAsync(cancellationToken) is not { } at)
            return null;
        return new PlacedSplit(
            orderId,
            BusinessCalendar.ToLocal(cutOff.NextAfter(at)),
            await placed.OrderBy(order => order.Location.NormalizedName).ThenBy(order => order.Id)
                .Select(order => new PlacedBranchOrder(order.Id, order.Location.Name, order.Location.Town.Name))
                .ToListAsync(cancellationToken),
            options.Value.Contact);
    }

    private IQueryable<LocationOrder> Placed(int masterLocationId, CustomerAccess buyer, int orderId) =>
        db.LocationOrders.AsNoTracking().Where(order => order.CustomerContactId == buyer.ContactId &&
            order.OrderedById == masterLocationId && order.SplitFromId == orderId);

    // The same lines and offers always give the same text, whatever order they come in.
    private static void Append(
        StringBuilder text, int branchId, IEnumerable<ReviewedLine> lines, IEnumerable<ReviewedOffer> offers)
    {
        text.Append(CultureInfo.InvariantCulture, $"branch {branchId}\n");
        foreach (ReviewedLine line in lines.OrderBy(line => line.ProductId))
            text.Append(CultureInfo.InvariantCulture, $"{line.ProductId} {line.Quantity:0.######} {line.UnitPrice:0.######}\n");
        foreach (ReviewedOffer offer in offers.OrderBy(offer => offer.PromotionId))
            text.Append(CultureInfo.InvariantCulture, $"offer {offer.PromotionId} {offer.Quantity:0.######} {offer.Discount:0.######}\n");
    }

    private static string Hash(StringBuilder text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
}

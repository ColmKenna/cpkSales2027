using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.Core.NotSupplied;

/// <summary>What the signed-in rep said with this tablet about Orders that lost products at their cut-off.</summary>
public sealed class AnswerBook(WorkFiles<CapturedAnswer> files, TimeProvider timeProvider)
    : WorkBook<CapturedAnswer>("Not supplied update", files, timeProvider)
{
    /// <summary>
    ///     Saves that the rep told the customer about an Order, or takes that back. It takes the place of what they said
    ///     before and that can't have been sent yet. Going back to what the server knows leaves nothing to send. Returns
    ///     whether it is on the tablet.
    /// </summary>
    public async Task<bool> SaveAsync(RepSnapshot snapshot, NotSuppliedOrderDto order, bool isTold)
    {
        CapturedAnswer[] replaced = [.. All.Where(earlier => earlier.OrderId == order.Order.Id && earlier.CanDelete)];
        if (snapshot.NotSupplied.FirstOrDefault(known => known.Order.Id == order.Order.Id) is { } known &&
            Apply(known, snapshot, replaced).ToldAt is not null != isTold)
        {
            CapturedAnswer answer = Begin(new CapturedAnswer
            {
                Id = Guid.NewGuid(),
                RepId = snapshot.RepId,
                SnapshotId = snapshot.Id,
                LocationId = order.LocationId,
                Location = order.Location,
                Place = $"{order.Town}, {order.Customer}",
                StartedAt = Now,
                OrderId = order.Order.Id,
                IsTold = isTold
            });
            if (!await FinishAsync(answer))
            {
                // The button is as it was, so this must not look as if it were kept.
                await DiscardAsync(answer);
                return false;
            }
        }

        foreach (CapturedAnswer earlier in replaced)
            await DiscardAsync(earlier);
        return true;
    }

    /// <summary>An Order of the snapshot, with what the rep said about it here since.</summary>
    /// <param name="except">What to leave out, or null.</param>
    internal NotSuppliedOrderDto Apply(NotSuppliedOrderDto order, RepSnapshot snapshot, CapturedAnswer[]? except = null) =>
        order with { ToldAt = FindToldAt(order.Order.Id, order.ToldAt, snapshot, except) };

    /// <summary>When the rep told the customer about an Order, or null while they have not.</summary>
    /// <param name="known">What the snapshot says.</param>
    internal DateTimeOffset? FindToldAt(
        int orderId, DateTimeOffset? known, RepSnapshot snapshot, CapturedAnswer[]? except = null) =>
        All.FirstOrDefault(answer => answer.OrderId == orderId && answer.CountsOver(snapshot) &&
            except?.Contains(answer) != true) is { } latest
            ? latest.IsTold ? latest.SavedAt : null
            : known;

    protected override DateTimeOffset SavedAtOf(CapturedAnswer item, DateTimeOffset now) => now;
}

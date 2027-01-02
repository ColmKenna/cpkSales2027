using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A product that was taken off an order at its cut-off, for the rep to tell the customer. Product is null when the
///     rep may not see it.
/// </summary>
internal sealed record RepNotSuppliedLine(
    Guid ProductId, SavedProduct? Product, decimal Quantity, UnitOfMeasure Unit, NotSuppliedReason Reason)
{
    /// <summary>Whether it was free of charge.</summary>
    public bool IsFree { get; init; }

    /// <summary>Whether it was the free reward of an offer.</summary>
    public bool IsReward { get; init; }
}

/// <summary>
///     An order that lost products at its cut-off, which was at RemovedAt. ToldAt is when the rep said that they told the
///     customer, or null while they have not. Both are in the reps' local time.
/// </summary>
internal sealed record NotSuppliedOrder(
    RecordedOrder Order,
    int LocationId,
    string Location,
    string Customer,
    string Town,
    DateTimeOffset RemovedAt,
    DateTimeOffset? ToldAt,
    IReadOnlyList<RepNotSuppliedLine> Lines);

/// <summary>
///     Keeps track of what a rep still has to tell customers about products that were taken off their orders. Any call
///     at the location after that settles it, whoever makes it.
/// </summary>
internal sealed class NotSuppliedStore(
    OrderingDbContext db, RepProductStore products, BusinessCalendar calendar, TimeProvider timeProvider)
{
    /// <summary>
    ///     Lists the orders in <see cref="ToTell" /> that the rep has not told the customer about, latest cut-off first. Those that
    ///     they told the customer about today are there too, so that they can undo it.
    /// </summary>
    public async Task<IReadOnlyList<NotSuppliedOrder>> ReadAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        DateTimeOffset today = BusinessCalendar.StartOf(calendar.Today);

        // Any call at the location settles an order, so only a few of all the reps' orders are open at any time. They are
        // found first, since whose an online order is has to be worked out for each location. An order loses all its
        // lines at once, so each of them says the same about the whole order.
        // Each line looks up its own order, because SQL Server reads every order there is for a join.
        int[] open = await db.NotSuppliedLines
            .Where(line => (line.ToldAtUtc == null || line.ToldAtUtc >= today) &&
                !db.Calls.Any(call => call.CapturedAtUtc > line.RemovedAtUtc && call.LocationId ==
                    db.LocationOrders.Where(order => order.Id == line.OrderId).Select(order => order.LocationId).First()))
            .Select(line => line.OrderId)
            .Distinct()
            .ToArrayAsync(cancellationToken);
        if (open.Length == 0)
            return [];

        var orders = await ToTell(repId).AsNoTracking()
            .Where(order => open.Contains(order.Id))
            .Select(order => new
            {
                Order = new RecordedOrder(order.Id, order.State, order.Despatched),
                order.LocationId,
                Location = order.Location.Name,
                Customer = order.Location.Customer.Name,
                Town = order.Location.Town.Name,
                Lines = order.NotSuppliedLines.Select(line => new
                {
                    line.ProductId,
                    line.IsFree,
                    line.IsReward,
                    line.Quantity,
                    line.Unit,
                    line.Reason,
                    line.RemovedAtUtc,
                    line.ToldAtUtc
                }).ToList()
            })
            .ToListAsync(cancellationToken);
        if (orders.Count == 0)
            return [];

        Guid[] productIds = [.. orders.SelectMany(order => order.Lines).Select(line => line.ProductId).Distinct()];
        Dictionary<Guid, SavedProduct> visible = await products.VisibleTo(repId)
            .Where(item => productIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, item => new SavedProduct(item.Sku, item.Name), cancellationToken);

        return
        [
            .. orders
                .OrderByDescending(order => order.Lines[0].RemovedAtUtc)
                .ThenByDescending(order => order.Order.Id)
                .Select(order => new NotSuppliedOrder(
                    order.Order,
                    order.LocationId,
                    order.Location,
                    order.Customer,
                    order.Town,
                    BusinessCalendar.ToLocal(order.Lines[0].RemovedAtUtc),
                    order.Lines[0].ToldAtUtc is { } toldAt ? BusinessCalendar.ToLocal(toldAt) : null,
                    [
                        // Products that the rep may not see have no name to sort by, so they come last.
                        .. order.Lines
                            .Select(line => new RepNotSuppliedLine(
                                line.ProductId,
                                visible.GetValueOrDefault(line.ProductId),
                                line.Quantity,
                                line.Unit,
                                line.Reason) { IsFree = line.IsFree, IsReward = line.IsReward })
                            .OrderBy(line => line.Product is null)
                            .ThenBy(line => line.Product?.Name, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(line => line.Product?.Sku, StringComparer.Ordinal)
                            .ThenBy(line => line.IsFree)
                            .ThenBy(line => line.IsReward)
                    ]))
        ];
    }

    /// <summary>
    ///     Records that the rep told the customer what was not supplied on an order of theirs. Doing it again keeps the
    ///     first time. Returns false when the order is not theirs or lost nothing.
    /// </summary>
    public async Task<bool> TellAsync(
        int locationId, string repId, int orderId, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        IQueryable<NotSuppliedLine> lines = LinesOf(locationId, repId, orderId);
        return await lines.Where(line => line.ToldAtUtc == null)
                .ExecuteUpdateAsync(line => line.SetProperty(l => l.ToldAtUtc, now), cancellationToken) > 0 ||
            await lines.AnyAsync(cancellationToken);
    }

    /// <summary>
    ///     Takes back that the rep told the customer. Doing it again is safe. Returns false when the order is not theirs
    ///     or lost nothing.
    /// </summary>
    public async Task<bool> UndoAsync(
        int locationId, string repId, int orderId, CancellationToken cancellationToken = default) =>
        await LinesOf(locationId, repId, orderId).ExecuteUpdateAsync(
            line => line.SetProperty(l => l.ToldAtUtc, (DateTimeOffset?)null), cancellationToken) > 0;

    /// <summary>
    ///     Saves what a rep said on a tablet about an order, as of when they said it. The first time that they told the
    ///     customer counts, and one that is later than this is not taken back. Returns what was not so any more when it
    ///     arrived, or null when the order was never theirs to tell about or lost nothing.
    /// </summary>
    /// <param name="isTold">Whether they told the customer. Otherwise they take that back.</param>
    /// <param name="wasTheirs">Whether the rep could work at the location when they said it.</param>
    public async Task<CaptureChange[]?> SaveCapturedAsync(
        int locationId, string repId, int orderId, bool isTold, DateTimeOffset capturedAt, bool wasTheirs,
        CancellationToken cancellationToken = default)
    {
        IQueryable<NotSuppliedLine> lines = LinesOf(locationId, repId, orderId);
        bool isTheirs = await lines.AnyAsync(cancellationToken);

        // An order that the customer placed online goes with the location, and the rep told that customer all the same.
        if (!isTheirs && wasTheirs)
            lines = db.NotSuppliedLines.Where(line => line.OrderId == orderId && db.LocationOrders.Any(order =>
                order.Id == orderId && order.LocationId == locationId && order.RepId == null));
        var saved = await lines.OrderBy(line => line.ProductId).Select(line => new { line.ToldAtUtc })
            .FirstOrDefaultAsync(cancellationToken);
        if (saved is null)
            return null;

        bool isToldLater = saved.ToldAtUtc > capturedAt;
        DateTimeOffset? toldAt = isTold ? capturedAt : null;
        if (isTold ? saved.ToldAtUtc is null || isToldLater : !isToldLater)
            await lines.ExecuteUpdateAsync(line => line.SetProperty(l => l.ToldAtUtc, toldAt), cancellationToken);
        return !isTheirs ? [CaptureChange.LocationReassigned]
            : isToldLater && !isTold ? [CaptureChange.ToldLater]
            : [];
    }

    private IQueryable<NotSuppliedLine> LinesOf(int locationId, string repId, int orderId) =>
        db.NotSuppliedLines.Where(line => line.OrderId == orderId && ToTell(repId).Any(order =>
            order.Id == orderId && order.LocationId == locationId));

    /// <summary>
    ///     The orders whose customer the rep tells what was not supplied: those that they took, and those that customers
    ///     placed online for a location that is theirs now.
    /// </summary>
    private IQueryable<LocationOrder> ToTell(string repId)
    {
        IQueryable<Location> owned = db.OwnersNow().Where(owner => owner.RepId == repId).Select(owner => owner.Location);
        return db.LocationOrders.Where(order => order.RepId == repId ||
            (order.RepId == null && owned.Any(location => location.Id == order.LocationId)));
    }
}

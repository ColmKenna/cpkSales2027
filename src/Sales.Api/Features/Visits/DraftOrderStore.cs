using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A line on a draft. Product is null when the rep may no longer see it, and the line must then go before the
///     order can be submitted. UsualQuantity is what the location usually orders, given only when this is a lot more.
/// </summary>
internal sealed record DraftOrderLine(Guid ProductId, RepProduct? Product, int Quantity, int? UsualQuantity);

/// <summary>A product that was marked low. WasRemoved says that the rep took it off this order.</summary>
internal sealed record LowProduct(RepProduct Product, int? Count, bool WasRemoved);

/// <summary>The low products of one call. CalledAt is in the reps' local time.</summary>
internal sealed record LowProducts(DateTimeOffset CalledAt, IReadOnlyList<LowProduct> Items);

/// <summary>
///     What a rep needs to build an order. Id is null when the order has not been started. Low comes from the call
///     that the order was taken on, or else from the location's latest call, and is null when there is none.
/// </summary>
internal sealed record DraftOrder(
    int? Id, LocationSummary Location, IReadOnlyList<DraftOrderLine> Lines, LowProducts? Low);

/// <summary>A line as the rep reviewed it, already checked by <see cref="DraftOrderEndpoints" />.</summary>
internal sealed record ReviewedLine(Guid ProductId, int Quantity, decimal UnitPrice);

internal enum DraftOrderStatus
{
    Done,

    /// <summary>The rep has no such order at the location.</summary>
    NotFound,

    /// <summary>The order was submitted, or the rep does not own the location now.</summary>
    Closed,

    /// <summary>A product does not exist, or the rep may not see it now.</summary>
    ProductUnavailable,

    /// <summary>The order has as many products as it can hold.</summary>
    Full,

    /// <summary>The order's lines or prices are not the ones that the rep reviewed.</summary>
    Changed
}

internal readonly record struct DraftOrderResult(DraftOrderStatus Status, int? OrderId = null);

/// <summary>Builds and submits a rep's orders. Every change to a draft is stored at once.</summary>
internal sealed class DraftOrderStore(
    OrderingDbContext db, CoverageStore coverage, RepProductStore products, TimeProvider timeProvider)
{
    /// <summary>How many of a location's submitted orders decide what it usually orders.</summary>
    public const int UsualOrders = 20;

    private const int MaxAttempts = 5;

    /// <summary>Reads a rep's draft, or what a new order starts from when there is no order id.</summary>
    public async Task<(DraftOrderStatus Status, DraftOrder? Order)> ReadAsync(
        int locationId, string repId, int? orderId, CancellationToken cancellationToken = default)
    {
        LocationOrder? order = null;
        if (orderId is not null)
        {
            order = await db.LocationOrders.AsNoTracking()
                .Include(o => o.Lines).Include(o => o.RemovedLines).AsSplitQuery()
                .SingleOrDefaultAsync(
                    o => o.Id == orderId && o.LocationId == locationId && o.RepId == repId, cancellationToken);
            if (order is null)
                return (DraftOrderStatus.NotFound, null);
            if (order.State != LocationOrderState.Draft)
                return (DraftOrderStatus.Closed, null);
        }

        if (await coverage.ReadOwnershipAsync(locationId, repId, cancellationToken) != RepOwnership.Current)
            return (DraftOrderStatus.Closed, null);

        // An order taken without a call carries on from whatever the location's latest call found.
        var call = await db.Calls.AsNoTracking()
            .Where(c => order != null && order.CallId != null ? c.Id == order.CallId : c.LocationId == locationId)
            .OrderByDescending(c => c.CapturedAtUtc)
            .ThenByDescending(c => c.Id)
            .Select(c => new
            {
                c.CapturedAtUtc,
                Low = c.StockLines.Where(line => line.IsLow).Select(line => new { line.ProductId, line.Count }).ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);
        LocationOrderLine[] lines = [.. order?.Lines ?? []];
        Guid[] productIds = [.. lines.Select(line => line.ProductId).Union(call?.Low.Select(line => line.ProductId) ?? [])];
        Dictionary<Guid, RepProduct> visible = (await products.ReadAsync(repId, productIds, cancellationToken))
            .ToDictionary(product => product.Id);
        Dictionary<Guid, int> usual = await ReadUsualQuantitiesAsync(
            locationId, [.. lines.Select(line => line.ProductId)], cancellationToken);
        HashSet<Guid> removed = [.. (order?.RemovedLines ?? []).Select(line => line.ProductId)];

        LocationSummary location = await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId)
            .Select(l => new LocationSummary(
                l.Id, l.Name, new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name)))
            .SingleAsync(cancellationToken);
        return (DraftOrderStatus.Done, new DraftOrder(
            order?.Id,
            location,
            [
                .. lines
                    .Select(line => new DraftOrderLine(
                        line.ProductId,
                        visible.GetValueOrDefault(line.ProductId),
                        line.Quantity,
                        usual.TryGetValue(line.ProductId, out int quantity) && line.Quantity > 2 * quantity
                            ? quantity
                            : null))
                    .OrderBy(line => line.Product?.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(line => line.Product?.Sku, StringComparer.Ordinal)
            ],
            call is null
                ? null
                : new LowProducts(
                    BusinessCalendar.ToLocal(call.CapturedAtUtc),
                    [
                        .. call.Low
                            .Where(line => visible.ContainsKey(line.ProductId))
                            .Select(line => new LowProduct(
                                visible[line.ProductId], line.Count, removed.Contains(line.ProductId)))
                            .OrderBy(low => low.Product.Name, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(low => low.Product.Sku, StringComparer.Ordinal)
                    ])));
    }

    /// <summary>
    ///     Starts an order without a call, with its first line. Starting it again with the same submission id
    ///     changes that line on the first one instead.
    /// </summary>
    public async Task<DraftOrderResult> StartAsync(
        int locationId,
        string repId,
        Guid submissionId,
        OrderEntry line,
        CancellationToken cancellationToken = default)
    {
        if (await FindStartedAsync() is { } started)
            return await SetLineAsync(locationId, repId, started, line, cancellationToken);
        if (await coverage.ReadOwnershipAsync(locationId, repId, cancellationToken) != RepOwnership.Current)
            return new DraftOrderResult(DraftOrderStatus.Closed);
        if (!await IsVisibleAsync(repId, line.ProductId, cancellationToken))
            return new DraftOrderResult(DraftOrderStatus.ProductUnavailable);

        // Owning the location means that the rep is saved already, because the assignment refers to them.
        var order = new LocationOrder
        {
            LocationId = locationId,
            RepId = repId,
            State = LocationOrderState.Draft,
            CapturedAtUtc = timeProvider.GetUtcNow(),
            SubmissionId = submissionId,
            Lines = [new LocationOrderLine { ProductId = line.ProductId, Quantity = line.Quantity }]
        };

        // Two copies of one request can arrive together. The index lets one in, and the other finds it.
        int? other = null;
        bool added = await db.TryInsertAsync(
            order, async () => (other = await FindStartedAsync()) is not null, cancellationToken);
        return added
            ? new DraftOrderResult(DraftOrderStatus.Done, order.Id)
            : await SetLineAsync(locationId, repId, other!.Value, line, cancellationToken);

        Task<int?> FindStartedAsync() => db.LocationOrders
            .Where(o => o.RepId == repId && o.SubmissionId == submissionId)
            .Select(o => (int?)o.Id)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>Puts a product on a draft, or changes how many of it are ordered.</summary>
    public Task<DraftOrderResult> SetLineAsync(
        int locationId, string repId, int orderId, OrderEntry entry, CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, repId, orderId, async order =>
        {
            if (!await IsVisibleAsync(repId, entry.ProductId, cancellationToken))
                return DraftOrderStatus.ProductUnavailable;

            if (order.Lines.SingleOrDefault(line => line.ProductId == entry.ProductId) is { } line)
                line.Quantity = entry.Quantity;
            else if (order.Lines.Count >= CallLimits.MaxOrderLines)
                return DraftOrderStatus.Full;
            else
                order.Lines.Add(new LocationOrderLine { ProductId = entry.ProductId, Quantity = entry.Quantity });

            if (order.RemovedLines.SingleOrDefault(removed => removed.ProductId == entry.ProductId) is { } earlier)
                order.RemovedLines.Remove(earlier);
            return DraftOrderStatus.Done;
        }, cancellationToken);

    /// <summary>Takes a product off a draft. Doing it again changes nothing.</summary>
    public Task<DraftOrderResult> RemoveLineAsync(
        int locationId, string repId, int orderId, Guid productId, CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, repId, orderId, order =>
        {
            if (order.Lines.SingleOrDefault(line => line.ProductId == productId) is { } line)
            {
                order.Lines.Remove(line);
                order.RemovedLines.Add(new RemovedOrderLine { ProductId = productId });
            }

            return Task.FromResult(DraftOrderStatus.Done);
        }, cancellationToken);

    /// <summary>
    ///     Submits a draft and fixes its prices, provided that it still is what the rep reviewed. Submitting the
    ///     same order again succeeds without changing it.
    /// </summary>
    public Task<DraftOrderResult> SubmitAsync(
        int locationId,
        string repId,
        int orderId,
        IReadOnlyCollection<ReviewedLine> reviewed,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, repId, orderId, async order =>
        {
            Guid[] productIds = [.. order.Lines.Select(line => line.ProductId)];
            Dictionary<Guid, decimal> prices = (await products.ReadAsync(repId, productIds, cancellationToken))
                .ToDictionary(product => product.Id, product => product.UnitPrice);
            if (prices.Count != productIds.Length)
                return DraftOrderStatus.ProductUnavailable;
            if (!reviewed.ToHashSet().SetEquals(order.Lines.Select(line =>
                    new ReviewedLine(line.ProductId, line.Quantity, prices[line.ProductId]))))
                return DraftOrderStatus.Changed;

            foreach (LocationOrderLine line in order.Lines)
                line.UnitPrice = prices[line.ProductId];
            order.State = LocationOrderState.Pending;
            order.SubmittedAtUtc = timeProvider.GetUtcNow();
            return DraftOrderStatus.Done;
        }, cancellationToken, order => reviewed.ToHashSet().SetEquals(order.Lines
            .Where(line => line.UnitPrice is not null)
            .Select(line => new ReviewedLine(line.ProductId, line.Quantity, line.UnitPrice!.Value))));

    /// <summary>
    ///     Applies a change to a draft of the rep's, and saves it unless the change refuses. It starts again from
    ///     what is stored when another request changes the order first.
    /// </summary>
    /// <param name="isDoneAlready">Tells whether an order that is no longer a draft is what the change would make.</param>
    private async Task<DraftOrderResult> ChangeAsync(
        int locationId,
        string repId,
        int orderId,
        Func<LocationOrder, Task<DraftOrderStatus>> changeAsync,
        CancellationToken cancellationToken,
        Func<LocationOrder, bool>? isDoneAlready = null)
    {
        for (int attempt = 1; ; attempt++)
        {
            db.ChangeTracker.Clear();
            LocationOrder? order = await db.LocationOrders
                .Include(o => o.Lines).Include(o => o.RemovedLines).AsSplitQuery()
                .SingleOrDefaultAsync(
                    o => o.Id == orderId && o.LocationId == locationId && o.RepId == repId, cancellationToken);
            if (order is null)
                return new DraftOrderResult(DraftOrderStatus.NotFound);
            if (order.State != LocationOrderState.Draft)
                return isDoneAlready?.Invoke(order) == true
                    ? new DraftOrderResult(DraftOrderStatus.Done, orderId)
                    : new DraftOrderResult(DraftOrderStatus.Closed);
            if (await coverage.ReadOwnershipAsync(locationId, repId, cancellationToken) != RepOwnership.Current)
                return new DraftOrderResult(DraftOrderStatus.Closed);

            DraftOrderStatus status = await changeAsync(order);
            if (status != DraftOrderStatus.Done)
                return new DraftOrderResult(status);

            order.Revision++;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return new DraftOrderResult(DraftOrderStatus.Done, orderId);
            }
            catch (DbUpdateException) when (attempt < MaxAttempts)
            {
                // The revision moved on, or another request has just added the same line.
            }
        }
    }

    private async Task<bool> IsVisibleAsync(string repId, Guid productId, CancellationToken cancellationToken) =>
        (await products.ReadAsync(repId, [productId], cancellationToken)).Count > 0;

    /// <summary>
    ///     Works out how many of each product the location usually orders: the middle quantity on its latest
    ///     submitted orders, whoever took them. One order is not a habit, so a product needs at least two.
    /// </summary>
    private async Task<Dictionary<Guid, int>> ReadUsualQuantitiesAsync(
        int locationId, Guid[] productIds, CancellationToken cancellationToken)
    {
        if (productIds.Length == 0)
            return [];

        var ordered = await db.LocationOrders.AsNoTracking()
            .Where(order => order.LocationId == locationId && order.State != LocationOrderState.Draft)
            .OrderByDescending(order => order.CapturedAtUtc)
            .ThenByDescending(order => order.Id)
            .Take(UsualOrders)
            .SelectMany(order => order.Lines)
            .Where(line => productIds.Contains(line.ProductId))
            .Select(line => new { line.ProductId, line.Quantity })
            .ToListAsync(cancellationToken);
        return ordered.GroupBy(line => line.ProductId, line => line.Quantity)
            .Where(quantities => quantities.Count() > 1)
            .ToDictionary(quantities => quantities.Key, quantities =>
            {
                int[] sorted = [.. quantities.Order()];
                return (int)Math.Round(
                    (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2m, MidpointRounding.AwayFromZero);
            });
    }
}

using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A line on an order. Product is null when the rep may no longer see it, and the line must then go before a
///     draft can be submitted. UnitPrice is the fixed price on a submitted order and today's on a draft, where it is
///     null without a product. UsualQuantity is what the location usually orders, given only when this is a lot more.
/// </summary>
internal sealed record DraftOrderLine(
    Guid ProductId, RepProduct? Product, int Quantity, decimal? UnitPrice, int? UsualQuantity);

/// <summary>A product that was marked low. WasRemoved says that the rep took it off this order.</summary>
internal sealed record LowProduct(RepProduct Product, int? Count, bool WasRemoved);

/// <summary>
///     The low products of one call, or of a call and its follow-ups together. CalledAt is when the call was made, in
///     the reps' local time.
/// </summary>
internal sealed record LowProducts(DateTimeOffset CalledAt, bool HasFollowUps, IReadOnlyList<LowProduct> Items);

/// <summary>
///     What a rep needs to build an order, or to change one that is pending. Id is null when the order has not been
///     started. CanEdit is false for a draft at a location that is no longer the rep's, which they can only delete.
///     Low comes from the call that the order was taken on, or else from the location's latest call with the calls
///     that it is linked to, and is null when there is none. CutOffAt is when a pending order is accepted, or the
///     next cut-off for one that is not submitted, in the reps' local time.
/// </summary>
internal sealed record DraftOrder(
    int? Id,
    LocationOrderState State,
    bool CanEdit,
    LocationSummary Location,
    IReadOnlyList<DraftOrderLine> Lines,
    LowProducts? Low,
    DateTimeOffset CutOffAt);

/// <summary>A line as the rep reviewed it, already checked by <see cref="DraftOrderEndpoints" />.</summary>
internal sealed record ReviewedLine(Guid ProductId, int Quantity, decimal UnitPrice);

internal enum DraftOrderStatus
{
    Done,

    /// <summary>The rep has no such order at the location.</summary>
    NotFound,

    /// <summary>
    ///     The order is not in the state that the change is for, or it needs the rep to own the location and they
    ///     do not own it now.
    /// </summary>
    Closed,

    /// <summary>A product does not exist, or the rep may not see it now.</summary>
    ProductUnavailable,

    /// <summary>The order has as many products as it can hold.</summary>
    Full,

    /// <summary>The order's lines or prices are not the ones that the rep reviewed.</summary>
    Changed,

    /// <summary>A submitted order cannot be left without lines. The rep can cancel it instead.</summary>
    LastLine
}

internal readonly record struct DraftOrderResult(DraftOrderStatus Status, int? OrderId = null);

/// <summary>
///     Builds and submits a rep's orders, and changes or cancels them until they are accepted. Every change is stored
///     at once. A submitted order stays the business of the rep who took it, even when the location is assigned to
///     someone else, because nobody else can change it.
/// </summary>
internal sealed class DraftOrderStore(
    OrderingDbContext db,
    CoverageStore coverage,
    RepProductStore products,
    OrderCutOff cutOff,
    TimeProvider timeProvider)
{
    /// <summary>How many of a location's submitted orders decide what it usually orders.</summary>
    public const int UsualOrders = 20;

    private const int MaxAttempts = 5;

    /// <summary>Reads a rep's draft or pending order, or what a new order starts from when there is no order id.</summary>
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
            if (!IsOpen(order))
                return (DraftOrderStatus.Closed, null);
        }

        LocationOrderState state = order?.State ?? LocationOrderState.Draft;
        bool isAssigned =
            await coverage.ReadOwnershipAsync(locationId, repId, cancellationToken) == RepOwnership.Current;
        if (order is null && !isAssigned)
            return (DraftOrderStatus.Closed, null);

        // An order taken without a call carries on from whatever the location's latest call found. A rep who does
        // not own the location now sees only their own calls there.
        int? callId = order?.CallId;
        var call = await db.Calls.AsNoTracking()
            .Where(c => callId != null
                ? c.Id == callId
                : c.LocationId == locationId && (isAssigned || c.RepId == repId))
            .OrderByDescending(c => c.CapturedAtUtc)
            .ThenByDescending(c => c.Id)
            .Select(c => new
            {
                c.CapturedAtUtc,
                OriginalId = c.FollowUpOfId ?? c.Id,
                Stock = c.StockLines.Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow)).ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);

        // A follow-up only says what was added, so on its own it would hide what was low on the first call.
        var lowCalls = call is null ? [] : new[] { call }.ToList();
        if (callId is null && call is not null)
            lowCalls = await db.Calls.AsNoTracking()
                .Where(c => (c.Id == call.OriginalId || c.FollowUpOfId == call.OriginalId) &&
                    (isAssigned || c.RepId == repId))
                .OrderBy(c => c.CapturedAtUtc)
                .ThenBy(c => c.Id)
                .Select(c => new
                {
                    c.CapturedAtUtc,
                    OriginalId = c.FollowUpOfId ?? c.Id,
                    Stock = c.StockLines.Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow)).ToList()
                })
                .ToListAsync(cancellationToken);
        StockEntry[] lowStock =
            [.. StockReadings.Combine(lowCalls.SelectMany(c => c.Stock)).Values.Where(line => line.IsLow)];
        LocationOrderLine[] lines = [.. order?.Lines ?? []];
        Guid[] productIds = [.. lines.Select(line => line.ProductId).Union(lowStock.Select(line => line.ProductId))];
        Dictionary<Guid, RepProduct> visible = (await products.ReadAsync(repId, productIds, cancellationToken))
            .ToDictionary(product => product.Id);
        Dictionary<Guid, int> usual = isAssigned
            ? await ReadUsualQuantitiesAsync(
                locationId, orderId, [.. lines.Select(line => line.ProductId)], cancellationToken)
            : [];
        HashSet<Guid> removed = [.. (order?.RemovedLines ?? []).Select(line => line.ProductId)];

        LocationSummary location = await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId)
            .Select(l => new LocationSummary(
                l.Id, l.Name, new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name)))
            .SingleAsync(cancellationToken);
        return (DraftOrderStatus.Done, new DraftOrder(
            order?.Id,
            state,
            isAssigned || state == LocationOrderState.Pending,
            location,
            [
                .. lines
                    .Select(line => new DraftOrderLine(
                        line.ProductId,
                        visible.GetValueOrDefault(line.ProductId),
                        line.Quantity,
                        line.UnitPrice ?? visible.GetValueOrDefault(line.ProductId)?.UnitPrice,
                        usual.TryGetValue(line.ProductId, out int quantity) && line.Quantity > 2 * quantity
                            ? quantity
                            : null))
                    .OrderBy(line => line.Product?.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(line => line.Product?.Sku, StringComparer.Ordinal)
            ],
            lowCalls.Count == 0
                ? null
                : new LowProducts(
                    BusinessCalendar.ToLocal(lowCalls[0].CapturedAtUtc),
                    lowCalls.Count > 1,
                    [
                        .. lowStock
                            .Where(line => visible.ContainsKey(line.ProductId))
                            .Select(line => new LowProduct(
                                visible[line.ProductId], line.Count, removed.Contains(line.ProductId)))
                            .OrderBy(low => low.Product.Name, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(low => low.Product.Sku, StringComparer.Ordinal)
                    ]),
            BusinessCalendar.ToLocal(cutOff.NextAfter(order?.SubmittedAtUtc ?? timeProvider.GetUtcNow()))));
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
            return await SetLineAsync(
                locationId, repId, started, line, cancellationToken: cancellationToken);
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
            : await SetLineAsync(
                locationId, repId, other!.Value, line, cancellationToken: cancellationToken);

        Task<int?> FindStartedAsync() => db.LocationOrders
            .Where(o => o.RepId == repId && o.SubmissionId == submissionId)
            .Select(o => (int?)o.Id)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    ///     Puts a product on an order, or changes how many of it are ordered. On a submitted order, a product that is
    ///     there already keeps its price, and a new one gets today's.
    /// </summary>
    /// <param name="state">The state that the rep saw the order in, draft or pending.</param>
    /// <param name="seenPrice">The price that the rep saw. A submitted order takes a new product only at that price.</param>
    public Task<DraftOrderResult> SetLineAsync(
        int locationId,
        string repId,
        int orderId,
        OrderEntry entry,
        LocationOrderState state = LocationOrderState.Draft,
        decimal? seenPrice = null,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, repId, orderId, state, async order =>
        {
            RepProduct? product =
                (await products.ReadAsync(repId, [entry.ProductId], cancellationToken)).SingleOrDefault();
            if (product is null)
                return DraftOrderStatus.ProductUnavailable;

            bool isSubmitted = state == LocationOrderState.Pending;
            if (order.Lines.SingleOrDefault(line => line.ProductId == entry.ProductId) is { } line)
                line.Quantity = entry.Quantity;
            else if (order.Lines.Count >= CallLimits.MaxOrderLines)
                return DraftOrderStatus.Full;
            else if (isSubmitted && seenPrice != product.UnitPrice)
                return DraftOrderStatus.Changed;
            else
                order.Lines.Add(new LocationOrderLine
                {
                    ProductId = entry.ProductId,
                    Quantity = entry.Quantity,
                    UnitPrice = isSubmitted ? product.UnitPrice : null
                });

            if (order.RemovedLines.SingleOrDefault(removed => removed.ProductId == entry.ProductId) is { } earlier)
                order.RemovedLines.Remove(earlier);
            return DraftOrderStatus.Done;
        }, cancellationToken);

    /// <summary>
    ///     Takes a product off an order. Doing it again changes nothing. A draft can be left empty, but a submitted
    ///     order keeps its last line.
    /// </summary>
    /// <param name="state">The state that the rep saw the order in, draft or pending.</param>
    public Task<DraftOrderResult> RemoveLineAsync(
        int locationId,
        string repId,
        int orderId,
        Guid productId,
        LocationOrderState state = LocationOrderState.Draft,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, repId, orderId, state, order =>
        {
            if (order.Lines.SingleOrDefault(line => line.ProductId == productId) is { } line)
            {
                if (state == LocationOrderState.Pending && order.Lines.Count == 1)
                    return Task.FromResult(DraftOrderStatus.LastLine);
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
        ChangeAsync(locationId, repId, orderId, LocationOrderState.Draft, async order =>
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
        }, cancellationToken, order => order.State != LocationOrderState.Cancelled && reviewed.ToHashSet().SetEquals(order.Lines
            .Where(line => line.UnitPrice is not null)
            .Select(line => new ReviewedLine(line.ProductId, line.Quantity, line.UnitPrice!.Value))));

    /// <summary>Cancels a submitted order that is not accepted yet. Cancelling it again changes nothing.</summary>
    public Task<DraftOrderResult> CancelAsync(
        int locationId, string repId, int orderId, CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, repId, orderId, LocationOrderState.Pending, order =>
        {
            order.State = LocationOrderState.Cancelled;
            return Task.FromResult(DraftOrderStatus.Done);
        }, cancellationToken, order => order.State == LocationOrderState.Cancelled);

    /// <summary>
    ///     Deletes a draft for good. The rep can do this after the location is assigned to someone else, because
    ///     nobody else can see the draft.
    /// </summary>
    public Task<DraftOrderResult> DeleteAsync(
        int locationId, string repId, int orderId, CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, repId, orderId, LocationOrderState.Draft, order =>
        {
            db.LocationOrders.Remove(order);
            return Task.FromResult(DraftOrderStatus.Done);
        }, cancellationToken, needsOwnership: false);

    // An order stops being open at its cut-off, even if it takes a moment longer to be marked as accepted.
    private bool IsOpen(LocationOrder order) =>
        order.State is LocationOrderState.Draft or LocationOrderState.Pending && !cutOff.HasPassedFor(order);

    /// <summary>
    ///     Applies a change to an order of the rep's, and saves it unless the change refuses. It starts again from
    ///     what is stored when another request changes the order first, such as the one that accepts it.
    /// </summary>
    /// <param name="state">The state that the order must be in, draft or pending.</param>
    /// <param name="isDoneAlready">Tells whether an order in another state is what the change would make.</param>
    /// <param name="needsOwnership">Whether a draft can change only while the rep owns the location.</param>
    private async Task<DraftOrderResult> ChangeAsync(
        int locationId,
        string repId,
        int orderId,
        LocationOrderState state,
        Func<LocationOrder, Task<DraftOrderStatus>> changeAsync,
        CancellationToken cancellationToken,
        Func<LocationOrder, bool>? isDoneAlready = null,
        bool needsOwnership = true)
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
            if (order.State != state || !IsOpen(order))
                return isDoneAlready?.Invoke(order) == true
                    ? new DraftOrderResult(DraftOrderStatus.Done, orderId)
                    : new DraftOrderResult(DraftOrderStatus.Closed);
            if (needsOwnership && state == LocationOrderState.Draft &&
                await coverage.ReadOwnershipAsync(locationId, repId, cancellationToken) != RepOwnership.Current)
                return new DraftOrderResult(DraftOrderStatus.Closed);

            DraftOrderStatus status = await changeAsync(order);
            if (status != DraftOrderStatus.Done)
                return new DraftOrderResult(status);

            // A repeated request changes nothing, and must not get in the way of others.
            if (!db.ChangeTracker.HasChanges())
                return new DraftOrderResult(DraftOrderStatus.Done, orderId);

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
    ///     other submitted orders, whoever took them. One order is not a habit, so a product needs at least two.
    ///     A cancelled order was not wanted, so it says nothing.
    /// </summary>
    private async Task<Dictionary<Guid, int>> ReadUsualQuantitiesAsync(
        int locationId, int? orderId, Guid[] productIds, CancellationToken cancellationToken)
    {
        if (productIds.Length == 0)
            return [];

        var ordered = await db.LocationOrders.AsNoTracking()
            .Where(order => order.LocationId == locationId && order.Id != orderId &&
                order.State != LocationOrderState.Draft && order.State != LocationOrderState.Cancelled)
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

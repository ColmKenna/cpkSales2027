using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.SelfService;

namespace Sales.Api.Features.Visits;

/// <summary>What one branch gets of a product. Zero is none.</summary>
internal sealed record BranchQuantity(int BranchId, decimal Quantity);

/// <summary>A product on a multi-branch order.</summary>
/// <param name="Product">Null when the rep may no longer see it. The line can then only be removed.</param>
/// <param name="Quantity">What every branch gets that is not in Adjustments. It can be zero.</param>
/// <param name="Adjustments">The chosen branches that the rep gave a quantity of their own.</param>
/// <param name="NeedsNewQuantity">Whether how the product is sold has changed since, so that the quantities don't fit.</param>
internal sealed record MultiBranchLine(
    Guid ProductId,
    RepProduct? Product,
    decimal Quantity,
    UnitOfMeasure Unit,
    IReadOnlyList<BranchQuantity> Adjustments,
    bool NeedsNewQuantity);

/// <summary>Says which multi-branch order the rep reviewed, and how it was then.</summary>
/// <param name="BranchIds">Every branch that the order was for, also those that get nothing.</param>
internal sealed record ReviewedSplit(int Id, int Revision, IReadOnlyCollection<int> BranchIds);

/// <summary>What a rep needs to start a multi-branch order at a Master Location, or to go on with it.</summary>
/// <param name="Id">Null when the rep has none there. It goes with Revision into a <see cref="ReviewedSplit" />.</param>
/// <param name="IsStarted">Whether the rep has one there. Without one, nothing is chosen.</param>
/// <param name="Branches">Every branch that is not closed for good, chosen or not.</param>
/// <param name="ClosedBranches">How many branches are left out of Branches.</param>
/// <param name="ChosenIds">The branches that the order is for, in the order of Branches.</param>
/// <param name="Dropped">How many that the rep chose have closed for good or left the chain since.</param>
/// <param name="Lines">By name.</param>
internal sealed record OpenMultiBranchOrder(
    int? Id,
    int Revision,
    LocationSummary Location,
    DateOnly Today,
    bool IsStarted,
    IReadOnlyList<ChainBranch> Branches,
    int ClosedBranches,
    IReadOnlyList<int> ChosenIds,
    int Dropped,
    IReadOnlyList<MultiBranchLine> Lines);

internal enum MultiBranchStatus
{
    Done,

    /// <summary>The rep may not work at the location, or it has no branches.</summary>
    NotFound,

    /// <summary>The Master Location is closed for good, or there is no order to change.</summary>
    Closed,

    /// <summary>The order is not what the rep reviewed any more.</summary>
    Changed,

    /// <summary>A product on it can't be ordered as it is, or no branch gets anything.</summary>
    NotReady,

    /// <summary>A branch that a buyer took off still gets products.</summary>
    BranchHasProducts,

    /// <summary>One of the branches is not one that the order can be for, or is for, any more.</summary>
    BranchesChanged,

    ProductUnavailable,

    /// <summary>A quantity does not fit how the product is sold, or no branch gets any.</summary>
    QuantityNotAllowed,
    Full
}

/// <summary>
///     Keeps the order that a rep, or a customer's buyer, builds for several branches of a chain. A rep who may work at the
///     Master Location can order for all of its branches, whoever those belong to, and a buyer for those in
///     <see cref="BuyerLocations.Branches" />. Each change is stored at once, so that they can stop and go on later, on
///     another device too.
/// </summary>
internal sealed class MultiBranchOrderStore(
    OrderingDbContext db,
    CoverageStore coverage,
    ChainStore chains,
    RepProductStore products,
    BusinessCalendar calendar,
    TimeProvider timeProvider)
{
    private const int MaxAttempts = 5;

    /// <summary>Order is null unless Status is Done.</summary>
    public async Task<(MultiBranchStatus Status, OpenMultiBranchOrder? Order)> ReadAsync(
        int masterLocationId, OrderTaker taker, CancellationToken cancellationToken = default)
    {
        if (await FindRefusalAsync(masterLocationId, taker, cancellationToken) is { } refusal)
            return (refusal, null);

        LocationSummary location = await db.Locations.AsNoTracking()
            .Where(l => l.Id == masterLocationId)
            .Select(l => new LocationSummary(
                l.Id,
                l.Name,
                new TownSummary(l.TownId, l.Town.Name, l.Town.County.Name, l.Town.County.Region.Name),
                false))
            .SingleAsync(cancellationToken);
        IReadOnlyList<ChainBranch> branches =
            await chains.ReadBranchesAsync(masterLocationId, taker.RepId, cancellationToken);
        if (taker.Buyer is not null)
        {
            HashSet<int> own = await OpenBranches(masterLocationId, taker).Select(l => l.Id).ToHashSetAsync(cancellationToken);
            branches = [.. branches.Where(branch => own.Contains(branch.Id))];
        }

        int all = await db.Locations.CountAsync(l => l.MasterLocationId == masterLocationId, cancellationToken);
        MultiBranchOrder? order = await ReadWholeAsync(Find(masterLocationId, taker).AsNoTracking(), cancellationToken);
        HashSet<int> stored = [.. order?.Branches.Select(branch => branch.LocationId) ?? []];
        int[] chosen = [.. branches.Select(branch => branch.Id).Where(stored.Contains)];
        return (MultiBranchStatus.Done, new OpenMultiBranchOrder(
            order?.Id,
            order?.Revision ?? 0,
            location,
            calendar.Today,
            order is not null,
            branches,
            all - branches.Count,
            chosen,
            stored.Count - chosen.Length,
            order is null ? [] : await DescribeLinesAsync(order, chosen, cancellationToken)));
    }

    /// <summary>
    ///     Starts the order, or changes which branches it is for. One that is added gets what every branch gets. One that
    ///     is taken off loses the quantities of its own. A buyer can only take off one that gets nothing.
    /// </summary>
    /// <param name="branchIds">At least one.</param>
    public async Task<MultiBranchStatus> SetBranchesAsync(
        int masterLocationId,
        OrderTaker taker,
        IReadOnlyCollection<int> branchIds,
        CancellationToken cancellationToken = default)
    {
        int[] wanted = [.. branchIds.Distinct()];
        return await ChangeAsync(masterLocationId, taker, async order =>
        {
            HashSet<int> open = await OpenBranches(masterLocationId, taker).Select(l => l.Id).ToHashSetAsync(cancellationToken);
            if (!wanted.All(open.Contains))
                return MultiBranchStatus.BranchesChanged;
            if (taker.Buyer is not null && order.Branches.Select(branch => branch.LocationId)
                    .Where(id => open.Contains(id) && !wanted.Contains(id))
                    .Any(id => order.Lines.Any(line => QuantityFor(line, id) > 0m)))
                return MultiBranchStatus.BranchHasProducts;

            foreach (MultiBranchOrderBranch gone in order.Branches.Where(b => !wanted.Contains(b.LocationId)).ToArray())
                order.Branches.Remove(gone);
            foreach (int added in wanted.Except(order.Branches.Select(branch => branch.LocationId)).ToArray())
                order.Branches.Add(new MultiBranchOrderBranch { LocationId = added });
            foreach (MultiBranchOrderLine line in order.Lines)
            foreach (MultiBranchOrderAdjustment gone in
                     line.Adjustments.Where(a => !wanted.Contains(a.LocationId)).ToArray())
                line.Adjustments.Remove(gone);
            return MultiBranchStatus.Done;
        }, cancellationToken, canStart: true);
    }

    /// <summary>
    ///     Puts a product on the order, or replaces every quantity of it. Doing it again changes nothing. A product that
    ///     can no longer be ordered can only be removed.
    /// </summary>
    /// <param name="quantity">What each chosen branch gets that has no adjustment.</param>
    /// <param name="adjustments">What other branches get instead, each one once.</param>
    public Task<MultiBranchStatus> SetLineAsync(
        int masterLocationId,
        OrderTaker taker,
        Guid productId,
        decimal quantity,
        UnitOfMeasure unit,
        IReadOnlyCollection<BranchQuantity> adjustments,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(masterLocationId, taker, async order =>
        {
            HashSet<int> open = await OpenBranches(masterLocationId, taker).Select(l => l.Id).ToHashSetAsync(cancellationToken);
            int[] chosen = [.. order.Branches.Select(branch => branch.LocationId).Where(open.Contains)];
            if (chosen.Length == 0 || !adjustments.All(adjustment => chosen.Contains(adjustment.BranchId)))
                return MultiBranchStatus.BranchesChanged;

            RepProduct? product = (await products.ReadAtAsync(
                masterLocationId, taker.RepId, [productId], cancellationToken)).SingleOrDefault();
            if (product is not { IsOrderable: true })
                return MultiBranchStatus.ProductUnavailable;
            bool reachesABranch = adjustments.Any(a => a.Quantity > 0m) ||
                (quantity > 0m && adjustments.Count < chosen.Length);
            if (!reachesABranch || !Fits(product.Measure, unit, [quantity, .. adjustments.Select(a => a.Quantity)]))
                return MultiBranchStatus.QuantityNotAllowed;

            MultiBranchOrderLine? line = order.Lines.SingleOrDefault(l => l.ProductId == productId);
            if (line is null)
            {
                if (order.Lines.Count >= CallLimits.MaxOrderLines)
                    return MultiBranchStatus.Full;
                line = new MultiBranchOrderLine { ProductId = productId, Quantity = quantity, Unit = unit };
                order.Lines.Add(line);
            }

            (line.Quantity, line.Unit) = (quantity, unit);
            foreach (MultiBranchOrderAdjustment old in line.Adjustments.ToArray())
            {
                if (adjustments.SingleOrDefault(a => a.BranchId == old.LocationId) is { } changed)
                    old.Quantity = changed.Quantity;
                else
                    line.Adjustments.Remove(old);
            }

            foreach (BranchQuantity added in adjustments.ExceptBy(
                         line.Adjustments.Select(a => a.LocationId), a => a.BranchId).ToArray())
                line.Adjustments.Add(new MultiBranchOrderAdjustment
                {
                    LocationId = added.BranchId, Quantity = added.Quantity
                });
            return MultiBranchStatus.Done;
        }, cancellationToken);

    /// <summary>
    ///     Changes what one branch gets of products that are on the order already, and leaves the other branches as they
    ///     are. A product that no branch gets any more leaves the order. A quantity can always go to zero, also of a
    ///     product that can no longer be ordered.
    /// </summary>
    /// <param name="quantities">By product. The products that are left out, or not on the order, change nothing.</param>
    public Task<MultiBranchStatus> SetBranchQuantitiesAsync(
        int masterLocationId,
        OrderTaker taker,
        int branchId,
        IReadOnlyDictionary<Guid, decimal> quantities,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(masterLocationId, taker, async order =>
        {
            HashSet<int> open = await OpenBranches(masterLocationId, taker).Select(l => l.Id).ToHashSetAsync(cancellationToken);
            int[] chosen = [.. order.Branches.Select(branch => branch.LocationId).Where(open.Contains)];
            if (!chosen.Contains(branchId))
                return MultiBranchStatus.BranchesChanged;

            (MultiBranchOrderLine Line, decimal Quantity)[] changes =
            [
                .. order.Lines.Where(line => quantities.TryGetValue(line.ProductId, out decimal quantity) &&
                        quantity != QuantityFor(line, branchId))
                    .Select(line => (line, quantities[line.ProductId]))
            ];
            Guid[] raised = [.. changes.Where(change => change.Quantity != 0m).Select(change => change.Line.ProductId)];
            Dictionary<Guid, RepProduct> sold = raised.Length == 0
                ? []
                : (await products.ReadAtAsync(masterLocationId, taker.RepId, raised, cancellationToken))
                .ToDictionary(product => product.Id);
            foreach ((MultiBranchOrderLine line, decimal quantity) in changes)
            {
                if (quantity != 0m)
                {
                    if (sold.GetValueOrDefault(line.ProductId) is not { IsOrderable: true } product)
                        return MultiBranchStatus.ProductUnavailable;
                    if (!Fits(product.Measure, line.Unit, [quantity]))
                        return MultiBranchStatus.QuantityNotAllowed;
                }

                if (line.Adjustments.SingleOrDefault(a => a.LocationId == branchId) is { } own)
                    own.Quantity = quantity;
                else
                    line.Adjustments.Add(new MultiBranchOrderAdjustment { LocationId = branchId, Quantity = quantity });
                if (chosen.All(id => QuantityFor(line, id) == 0m))
                    order.Lines.Remove(line);
            }

            return MultiBranchStatus.Done;
        }, cancellationToken);

    /// <summary>Takes a product off the order for every branch. Doing it again changes nothing.</summary>
    public Task<MultiBranchStatus> RemoveLineAsync(
        int masterLocationId, OrderTaker taker, Guid productId, CancellationToken cancellationToken = default) =>
        ChangeAsync(masterLocationId, taker, order =>
        {
            if (order.Lines.SingleOrDefault(l => l.ProductId == productId) is { } line)
                order.Lines.Remove(line);
            return Task.FromResult(MultiBranchStatus.Done);
        }, cancellationToken);

    /// <summary>
    ///     Turns the order into a draft for each branch that gets anything, and deletes it. The drafts are ordered by the
    ///     Master Location. Each is an ordinary order from then on, with the prices and offers of its own branch. Doing it
    ///     again changes nothing, and finds the same drafts.
    /// </summary>
    /// <param name="reviewed">The order as the rep reviewed it. Any other is refused.</param>
    /// <returns>How many orders there are now that were made from it. It is zero unless Status is Done.</returns>
    public async Task<(MultiBranchStatus Status, int Orders)> SplitAsync(
        int masterLocationId, string repId, ReviewedSplit reviewed, CancellationToken cancellationToken = default)
    {
        int made = 0;
        MultiBranchStatus status = await FinishAsync(
            masterLocationId,
            repId,
            reviewed.Id,
            (order, chosen) => order.Revision == reviewed.Revision && reviewed.BranchIds.ToHashSet().SetEquals(chosen),
            drafts =>
            {
                made = drafts.Count;
                return Task.FromResult(MultiBranchStatus.Done);
            },
            cancellationToken);
        if (status != MultiBranchStatus.Closed)
            return (status, status == MultiBranchStatus.Done ? made : 0);

        // A second copy of the request finds what the first one made.
        made = await db.LocationOrders.CountAsync(
            o => o.OrderedById == masterLocationId && o.RepId == repId && o.SplitFromId == reviewed.Id, cancellationToken);
        return (made > 0 ? MultiBranchStatus.Done : status, made);
    }

    /// <summary>
    ///     Replaces the order by one for each branch that gets anything. Each is a draft, ordered by the Master Location,
    ///     unless preparing them changes that.
    /// </summary>
    /// <param name="isReviewed">Tells from the order and its open branches whether it is what was reviewed.</param>
    /// <param name="prepareAsync">What to do with the new orders before they are saved. Only Done saves them.</param>
    /// <returns>Closed when the order is gone, which is so once it was finished.</returns>
    public Task<MultiBranchStatus> FinishAsync(
        int masterLocationId,
        OrderTaker taker,
        int orderId,
        Func<MultiBranchOrder, int[], bool> isReviewed,
        Func<IReadOnlyList<LocationOrder>, Task<MultiBranchStatus>> prepareAsync,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(masterLocationId, taker, async order =>
        {
            if (order.Id != orderId)
                return MultiBranchStatus.Closed;

            int[] chosen = await ReadChosenAsync(order, taker, cancellationToken);
            if (!isReviewed(order, chosen))
                return MultiBranchStatus.Changed;
            if (await SplitAsync(order, chosen, cancellationToken) is not { } drafts)
                return MultiBranchStatus.NotReady;

            MultiBranchStatus status = await prepareAsync(drafts);
            if (status != MultiBranchStatus.Done)
                return status;
            db.LocationOrders.AddRange(drafts);
            db.MultiBranchOrders.Remove(order);
            return MultiBranchStatus.Done;
        }, cancellationToken);

    /// <summary>
    ///     Makes the orders that <see cref="FinishAsync" /> would save, without saving them. Orders is null unless Status is
    ///     Done.
    /// </summary>
    public async Task<(MultiBranchStatus Status, int OrderId, IReadOnlyList<LocationOrder>? Orders)> PreviewSplitAsync(
        int masterLocationId, OrderTaker taker, CancellationToken cancellationToken = default)
    {
        if (await FindRefusalAsync(masterLocationId, taker, cancellationToken) is { } refusal)
            return (refusal, 0, null);
        if (await ReadWholeAsync(Find(masterLocationId, taker).AsNoTracking(), cancellationToken) is not { } order)
            return (MultiBranchStatus.Closed, 0, null);
        IReadOnlyList<LocationOrder>? drafts = await SplitAsync(
            order, await ReadChosenAsync(order, taker, cancellationToken), cancellationToken);
        return (drafts is null ? MultiBranchStatus.NotReady : MultiBranchStatus.Done, order.Id, drafts);
    }

    private async Task<int[]> ReadChosenAsync(
        MultiBranchOrder order, OrderTaker taker, CancellationToken cancellationToken)
    {
        HashSet<int> open = await OpenBranches(order.MasterLocationId, taker).Select(l => l.Id).ToHashSetAsync(cancellationToken);
        return [.. order.Branches.Select(branch => branch.LocationId).Where(open.Contains).Order()];
    }

    /// <summary>
    ///     Makes a draft for each chosen branch that gets anything. Null when a product can't be ordered as it is, or when no
    ///     branch gets anything.
    /// </summary>
    private async Task<IReadOnlyList<LocationOrder>?> SplitAsync(
        MultiBranchOrder order, int[] chosen, CancellationToken cancellationToken)
    {
        if ((await DescribeLinesAsync(order, chosen, cancellationToken))
            .Any(line => line is not { Product.IsOrderable: true, NeedsNewQuantity: false }))
            return null;

        DateTimeOffset now = timeProvider.GetUtcNow();
        LocationOrder[] drafts =
        [
            .. chosen.Select(branchId => new LocationOrder
            {
                LocationId = branchId,
                OrderedById = order.MasterLocationId,
                SplitFromId = order.Id,
                RepId = order.RepId,
                CustomerContactId = order.CustomerContactId,
                State = LocationOrderState.Draft,
                CapturedAtUtc = now,
                Lines =
                [
                    .. order.Lines
                        .Select(line => new LocationOrderLine
                        {
                            ProductId = line.ProductId, Quantity = QuantityFor(line, branchId), Unit = line.Unit
                        })
                        .Where(line => line.Quantity > 0m)
                ]
            }).Where(draft => draft.Lines.Count > 0)
        ];
        return drafts.Length == 0 ? null : drafts;
    }

    internal static decimal QuantityFor(MultiBranchOrderLine line, int branchId) =>
        line.Adjustments.SingleOrDefault(a => a.LocationId == branchId)?.Quantity ?? line.Quantity;

    /// <summary>Deletes the taker's order at the Master Location, if there is one, whoever that belongs to now.</summary>
    public Task DeleteAsync(int masterLocationId, OrderTaker taker, CancellationToken cancellationToken = default) =>
        OrdersOf(masterLocationId, taker).ExecuteDeleteAsync(cancellationToken);

    private IQueryable<Location> OpenBranches(int masterLocationId, OrderTaker taker) => taker.Buyer is { } buyer
        ? BuyerLocations.Branches(db, buyer, masterLocationId)
        : db.Locations.AsNoTracking().Where(l => l.MasterLocationId == masterLocationId).NotClosedForGood();

    private IQueryable<MultiBranchOrder> Find(int masterLocationId, OrderTaker taker) =>
        OrdersOf(masterLocationId, taker)
            .Include(o => o.Branches).Include(o => o.Lines).ThenInclude(line => line.Adjustments)
            .AsSplitQuery();

    private IQueryable<MultiBranchOrder> OrdersOf(int masterLocationId, OrderTaker taker)
    {
        IQueryable<MultiBranchOrder> there = db.MultiBranchOrders.Where(o => o.MasterLocationId == masterLocationId);
        return taker.Buyer is { ContactId: var contactId }
            ? there.Where(o => o.CustomerContactId == contactId)
            : there.Where(o => o.RepId == taker.RepId);
    }

    /// <summary>
    ///     Reads an order with its branches and lines, which takes several queries. It reads again when another request
    ///     changed the order between them and the parts no longer fit together.
    /// </summary>
    private async Task<MultiBranchOrder?> ReadWholeAsync(
        IQueryable<MultiBranchOrder> orders, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await orders.SingleOrDefaultAsync(cancellationToken);
            }
            catch (DbQueryConcurrencyException) when (attempt < MaxAttempts)
            {
                // Forget the parts that were read before it failed.
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<MultiBranchStatus?> FindRefusalAsync(
        int masterLocationId, OrderTaker taker, CancellationToken cancellationToken)
    {
        // A buyer is not told why there is nothing to order for.
        if (taker.RepId is not { } repId)
            return await OpenBranches(masterLocationId, taker).AnyAsync(cancellationToken) ? null : MultiBranchStatus.NotFound;
        if (!await coverage.IsAssignedAsync(masterLocationId, repId, cancellationToken) ||
            !await db.Locations.AnyAsync(l => l.MasterLocationId == masterLocationId, cancellationToken))
            return MultiBranchStatus.NotFound;
        return await db.IsClosedForGoodAsync(masterLocationId, cancellationToken) ? MultiBranchStatus.Closed : null;
    }

    /// <summary>
    ///     Applies a change and saves it unless the change refuses. It starts again from what is stored when another
    ///     request saves first, for example a second copy of the one that starts the order.
    /// </summary>
    private async Task<MultiBranchStatus> ChangeAsync(
        int masterLocationId,
        OrderTaker taker,
        Func<MultiBranchOrder, Task<MultiBranchStatus>> changeAsync,
        CancellationToken cancellationToken,
        bool canStart = false)
    {
        for (int attempt = 1; ; attempt++)
        {
            db.ChangeTracker.Clear();
            if (await FindRefusalAsync(masterLocationId, taker, cancellationToken) is { } refusal)
                return refusal;
            MultiBranchOrder? order = await ReadWholeAsync(Find(masterLocationId, taker), cancellationToken);
            if (order is null)
            {
                if (!canStart)
                    return MultiBranchStatus.Closed;

                // The location is assigned to a rep, so they are saved already, because the assignment refers to them.
                order = new MultiBranchOrder
                {
                    MasterLocationId = masterLocationId,
                    RepId = taker.RepId,
                    CustomerContactId = taker.Buyer?.ContactId,
                    StartedAtUtc = timeProvider.GetUtcNow()
                };
                db.Add(order);
            }

            MultiBranchStatus status = await changeAsync(order);
            if (status != MultiBranchStatus.Done)
            {
                // The order, its branches and its lines are read one after the other. Another request can have changed or
                // finished it in between, and what was refused is then not the order as it is.
                int? revision = await db.MultiBranchOrders.Where(o => o.Id == order.Id)
                    .Select(o => (int?)o.Revision).SingleOrDefaultAsync(cancellationToken);
                if (db.Entry(order).State != EntityState.Added && revision != order.Revision && attempt < MaxAttempts)
                    continue;
                return status;
            }

            if (!db.ChangeTracker.HasChanges())
                return status;

            order.Revision++;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return status;
            }
            catch (DbUpdateException) when (attempt < MaxAttempts)
            {
                // Another request of the same person's saved first.
            }
        }
    }

    private async Task<IReadOnlyList<MultiBranchLine>> DescribeLinesAsync(
        MultiBranchOrder order, int[] chosen, CancellationToken cancellationToken)
    {
        Dictionary<Guid, RepProduct> sold = (await products.ReadAtAsync(
                order.MasterLocationId, order.RepId, [.. order.Lines.Select(line => line.ProductId)], cancellationToken))
            .ToDictionary(product => product.Id);
        return
        [
            .. order.Lines
                .Select(line =>
                {
                    RepProduct? product = sold.GetValueOrDefault(line.ProductId);
                    BranchQuantity[] adjustments =
                    [
                        .. line.Adjustments.Where(a => chosen.Contains(a.LocationId))
                            .Select(a => new BranchQuantity(a.LocationId, a.Quantity))
                    ];
                    return new MultiBranchLine(
                        line.ProductId,
                        product,
                        line.Quantity,
                        line.Unit,
                        adjustments,
                        product is not null &&
                        !Fits(product.Measure, line.Unit, [line.Quantity, .. adjustments.Select(a => a.Quantity)]));
                })
                .OrderBy(line => line.Product?.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(line => line.ProductId)
        ];
    }

    private static bool Fits(ProductMeasure measure, UnitOfMeasure unit, IEnumerable<decimal> quantities) =>
        unit == measure.Unit &&
        quantities.All(quantity => quantity == 0m || Quantities.Fits(quantity, measure.Minimum, measure.Step));
}

using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Catalog;

internal sealed record BasePriceEntry(decimal Price, UnitOfMeasure Unit, DateTimeOffset? EffectiveFromUtc);

/// <summary>A base price that starts when a day begins in Ireland, for the unit that the product has then.</summary>
internal sealed record ScheduledPrice(decimal Price, DateOnly StartsOn);

/// <param name="Remaining">What has not been ordered since run-out began. Below zero when more was ordered than there was.</param>
internal sealed record RunOutDetails(decimal Quantity, decimal Remaining, DateTimeOffset Since);

/// <param name="HasPassed">Whether the day is over, so that reps and customers no longer see it.</param>
internal sealed record ExpectedBackDetails(DateOnly Day, bool HasPassed);

/// <summary>
///     A product with every base price it has had, newest first, and the ones that are still to start, soonest first.
/// </summary>
/// <param name="MarkedAs">
///     What Head Office has marked it as, which shows only while the product is not unavailable.
///     Unavailable means that it is retired.
/// </param>
/// <param name="RunOut">Null unless the product is marked as in run-out.</param>
/// <param name="ExpectedBack">Null unless the product is marked as temporarily unavailable with a day.</param>
internal sealed record ProductRecord(
    CatalogItemSummary Item,
    int? CategoryId,
    int? RestrictionGroupId,
    ProductAvailability Availability,
    ProductAvailability MarkedAs,
    RunOutDetails? RunOut,
    ExpectedBackDetails? ExpectedBack,
    IReadOnlyList<BasePriceEntry> Prices,
    IReadOnlyList<ScheduledPrice> ScheduledPrices)
{
    public bool IsWatched { get; init; }
    public string? WatchedNote { get; init; }
}

internal enum ChangeBasePriceStatus
{
    Changed,
    NotFound,
    CurrentPriceChanged
}

internal readonly record struct ChangeBasePriceResult(ChangeBasePriceStatus Status, CatalogItemSummary? Item = null);

internal enum SchedulePriceStatus
{
    Scheduled,
    NotFound,
    NotInFuture,
    DuplicateDate
}

internal enum SetMeasureStatus
{
    Set,
    NotFound,

    /// <summary>The unit cannot change during run-out, because what remains is counted in it.</summary>
    InRunOut
}

internal readonly record struct SetMeasureResult(SetMeasureStatus Status, CatalogItemSummary? Item = null);

internal enum SetRunOutStatus
{
    Set,
    NotFound,

    /// <summary>The product is not sold in the unit that the quantity is in.</summary>
    UnitChanged,

    /// <summary>The product is retired, and the caller did not ask to bring it back.</summary>
    Retired
}

internal enum MarkProductStatus
{
    Marked,
    NotFound,

    /// <summary>The product is retired, and the caller did not ask to bring it back.</summary>
    Retired
}

internal enum SetRestrictionGroupStatus
{
    Set,
    ProductNotFound,
    GroupNotAvailable
}

/// <summary>
///     Reads one product for Head Office, and changes its base prices, how it is sold, what it is marked as and its
///     restriction group. <see cref="ProductRetirementStore" /> retires it.
/// </summary>
internal sealed class ProductStore(OrderingDbContext db, TimeProvider timeProvider)
{
    /// <summary>Reads products in the order of their ids. Returns null when one of them does not exist.</summary>
    public async Task<IReadOnlyList<CatalogItemSummary>?> FindSummariesAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        Dictionary<Guid, CatalogItemSummary> found = await db.CatalogItems.AsNoTracking()
            .Where(item => productIds.Contains(item.Id))
            .Select(CatalogProjections.ToSummary)
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        return productIds.All(found.ContainsKey) ? [.. productIds.Select(id => found[id])] : null;
    }

    public async Task<ProductRecord?> FindAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        IQueryable<CatalogItem> listed = db.ListedItems();
        IQueryable<RunOutStock> runOut = db.RunOutStocks();
        var product = await db.CatalogItems.AsNoTracking()
            .Where(item => item.Id == productId)
            .Select(item => new
            {
                Item = new CatalogItemSummary(
                    item.Id, item.Sku, item.Name, item.UnitPrice, new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep)),
                item.CategoryId,
                item.RestrictionGroupId,
                item.MarkedAs,
                Availability = listed.Any(other => other.Id == item.Id)
                    ? item.MarkedAs
                    : ProductAvailability.Unavailable,
                item.RunOutQuantity,
                item.RunOutSinceUtc,
                item.ExpectedBack,
                item.IsWatched,
                item.WatchedNote,
                RunOutRemaining = item.MarkedAs == ProductAvailability.RunOut
                    ? runOut.Where(stock => stock.ProductId == item.Id).Select(stock => (decimal?)stock.Remaining).First()
                    : null
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (product is null)
            return null;

        // Read in full, not in pages: one product's price changes a few times a year.
        // A price without a start is older than the rest, and sorts last.
        List<BasePrice> prices = await db.BasePrices.AsNoTracking()
            .Where(price => price.CatalogItemId == productId)
            .OrderByDescending(price => price.EffectiveFromUtc)
            .ToListAsync(cancellationToken);

        return new ProductRecord(
            product.Item,
            product.CategoryId,
            product.RestrictionGroupId,
            product.Availability,
            product.MarkedAs,
            product.RunOutRemaining is { } remaining
                ? new RunOutDetails(
                    product.RunOutQuantity!.Value, remaining, BusinessCalendar.ToLocal(product.RunOutSinceUtc!.Value))
                : null,
            product.ExpectedBack is { } day
                ? new ExpectedBackDetails(day, HasPassed: day < new BusinessCalendar(timeProvider).Today)
                : null,
            [
                .. prices.Where(price => !price.IsScheduled).Select(price => new BasePriceEntry(
                    price.Price,
                    price.Unit,
                    price.EffectiveFromUtc is { } from ? BusinessCalendar.ToLocal(from) : null))
            ],
            [
                .. prices.Where(price => price.IsScheduled).Reverse().Select(price => new ScheduledPrice(
                    price.Price,
                    DateOnly.FromDateTime(BusinessCalendar.ToLocal(price.EffectiveFromUtc!.Value).DateTime)))
            ])
        {
            IsWatched = product.IsWatched,
            WatchedNote = product.WatchedNote
        };
    }

    /// <summary>
    ///     Gives a product a new base price from this moment and keeps the old one in its history. Orders hold
    ///     their own copy of the price, so the ones already placed do not change. Sending the current price
    ///     again succeeds and adds nothing to the history. Prices scheduled for later still start on their day.
    /// </summary>
    /// <param name="replacesPrice">The price the caller saw. Nothing changes when it is no longer current.</param>
    public async Task<ChangeBasePriceResult> ChangeBasePriceAsync(
        Guid productId, decimal price, decimal replacesPrice, CancellationToken cancellationToken = default)
    {
        // A scheduled price that is due comes before this change. Started afterwards, it would undo it.
        await StartDuePricesAsync(productId, cancellationToken);

        CatalogItem? item = await db.CatalogItems.SingleOrDefaultAsync(i => i.Id == productId, cancellationToken);
        if (item is null)
            return new ChangeBasePriceResult(ChangeBasePriceStatus.NotFound);

        if (item.UnitPrice == price)
            return new ChangeBasePriceResult(ChangeBasePriceStatus.Changed, CatalogProjections.MapToSummary(item));
        if (item.UnitPrice != replacesPrice)
            return new ChangeBasePriceResult(ChangeBasePriceStatus.CurrentPriceChanged);

        DateTimeOffset now = timeProvider.GetUtcNow();
        item.UnitPrice = price;
        item.BasePrices.Add(new BasePrice { Price = price, Unit = item.Unit, EffectiveFromUtc = now });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return new ChangeBasePriceResult(ChangeBasePriceStatus.Changed, CatalogProjections.MapToSummary(item));
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another request changed the price, the unit or the availability after it was read above. Saving over it would leave a history
            // whose last entry is not the current price.
            db.ChangeTracker.Clear();
            return new ChangeBasePriceResult(ChangeBasePriceStatus.CurrentPriceChanged);
        }
        catch (DbUpdateException)
        {
            // When the other request saved at this very instant, the history's unique index refuses this one first.
            db.ChangeTracker.Clear();
            if (await HasPriceFromAsync(productId, now, cancellationToken))
                return new ChangeBasePriceResult(ChangeBasePriceStatus.CurrentPriceChanged);
            throw;
        }
    }

    private Task<bool> HasPriceFromAsync(Guid productId, DateTimeOffset start, CancellationToken cancellationToken) =>
        db.BasePrices.AnyAsync(
            price => price.CatalogItemId == productId && price.EffectiveFromUtc == start, cancellationToken);

    /// <summary>
    ///     Gives a product a base price that starts when a later day begins in Ireland. Two prices cannot start on
    ///     the same day.
    /// </summary>
    public async Task<SchedulePriceStatus> SchedulePriceAsync(
        Guid productId, decimal price, DateOnly startsOn, CancellationToken cancellationToken = default)
    {
        DateTimeOffset start = BusinessCalendar.StartOf(startsOn);
        if (start <= timeProvider.GetUtcNow())
            return SchedulePriceStatus.NotInFuture;
        if (!await db.CatalogItems.AnyAsync(item => item.Id == productId, cancellationToken))
            return SchedulePriceStatus.NotFound;

        bool added = await db.TryInsertAsync(
            new BasePrice { CatalogItemId = productId, Price = price, EffectiveFromUtc = start, IsScheduled = true },
            () => db.BasePrices.AnyAsync(
                other => other.CatalogItemId == productId && other.EffectiveFromUtc == start, cancellationToken),
            cancellationToken);
        return added ? SchedulePriceStatus.Scheduled : SchedulePriceStatus.DuplicateDate;
    }

    /// <summary>Removes a price that has not started, or returns false when there is none for that day.</summary>
    public async Task<bool> CancelScheduledPriceAsync(
        Guid productId, DateOnly startsOn, CancellationToken cancellationToken = default)
    {
        DateTimeOffset start = BusinessCalendar.StartOf(startsOn);
        if (start <= timeProvider.GetUtcNow())
            return false;

        return await db.BasePrices
            .Where(price => price.CatalogItemId == productId && price.IsScheduled && price.EffectiveFromUtc == start)
            .ExecuteDeleteAsync(cancellationToken) > 0;
    }

    /// <summary>
    ///     Makes the scheduled prices whose day has come the current ones, for one product or for all of them, and
    ///     returns how many there were. When several are due for a product, the last one is its price.
    /// </summary>
    public async Task<int> StartDuePricesAsync(Guid? productId = null, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        IQueryable<BasePrice> due = db.BasePrices.Where(price => price.IsScheduled && price.EffectiveFromUtc <= now);
        IQueryable<CatalogItem> items = db.CatalogItems;
        if (productId is { } id)
        {
            due = due.Where(price => price.CatalogItemId == id);
            items = items.Where(item => item.Id == id);
        }

        // The prices stay scheduled until the items have them, so stopping between the two statements loses nothing:
        // the next attempt repeats the first one.
        await items
            .Where(item => due.Any(price => price.CatalogItemId == item.Id))
            .ExecuteUpdateAsync(
                item => item.SetProperty(
                    i => i.UnitPrice,
                    i => due.Where(price => price.CatalogItemId == i.Id)
                        .OrderByDescending(price => price.EffectiveFromUtc)
                        .Select(price => price.Price)
                        .First()),
                cancellationToken);
        return await due.ExecuteUpdateAsync(
            price => price
                .SetProperty(p => p.IsScheduled, false)
                .SetProperty(
                    p => p.Unit,
                    p => db.CatalogItems.Where(item => item.Id == p.CatalogItemId).Select(item => item.Unit).First()),
            cancellationToken);
    }

    /// <summary>
    ///     Changes how a product is sold, except for its unit while it is in run-out. Submitted orders hold their own
    ///     copy of the unit, so they do not change. The base price keeps its amount and is for the new unit from this
    ///     moment, which the price history shows.
    /// </summary>
    public async Task<SetMeasureResult> SetMeasureAsync(
        Guid productId, ProductMeasure measure, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            // A scheduled price that is due started while the product still had the old unit.
            await StartDuePricesAsync(productId, cancellationToken);

            db.ChangeTracker.Clear();
            CatalogItem? item = await db.CatalogItems.SingleOrDefaultAsync(i => i.Id == productId, cancellationToken);
            if (item is null)
                return new SetMeasureResult(SetMeasureStatus.NotFound);
            if (item.Unit != measure.Unit && item.MarkedAs == ProductAvailability.RunOut)
                return new SetMeasureResult(SetMeasureStatus.InRunOut);

            DateTimeOffset now = timeProvider.GetUtcNow();
            if (item.Unit != measure.Unit)
                item.BasePrices.Add(new BasePrice
                {
                    Price = item.UnitPrice, Unit = measure.Unit, EffectiveFromUtc = now
                });
            item.Unit = measure.Unit;
            item.MinimumQuantity = measure.Minimum;
            item.QuantityStep = measure.Step;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return new SetMeasureResult(SetMeasureStatus.Set, CatalogProjections.MapToSummary(item));
            }
            catch (DbUpdateConcurrencyException)
            {
                // The price, the unit or the availability changed after it was read above, and this depends on them all.
            }
            catch (DbUpdateException)
            {
                // Another request added to the history at this very instant. The next attempt has a later one.
                db.ChangeTracker.Clear();
                if (!await HasPriceFromAsync(productId, now, cancellationToken))
                    throw;
            }
        }
    }

    /// <summary>
    ///     Marks a product as active, discontinuing or temporarily unavailable, which shows at once unless it is
    ///     unavailable, and ends its run-out.
    /// </summary>
    /// <param name="expectedBack">Around when a temporarily unavailable product should be back, if that is known.</param>
    /// <param name="bringBack">Whether to change a retired product too, which ends its retirement.</param>
    public async Task<MarkProductStatus> MarkAsync(
        Guid productId,
        ProductAvailability markedAs,
        DateOnly? expectedBack = null,
        bool bringBack = false,
        CancellationToken cancellationToken = default)
    {
        int marked = await db.CatalogItems
            .Where(item => item.Id == productId && (bringBack || item.MarkedAs != ProductAvailability.Unavailable))
            .ExecuteUpdateAsync(
                item => item
                    .SetProperty(i => i.MarkedAs, markedAs)
                    .SetProperty(i => i.ExpectedBack, expectedBack)
                    .SetProperty(i => i.RunOutQuantity, (decimal?)null)
                    .SetProperty(i => i.RunOutSinceUtc, (DateTimeOffset?)null),
                cancellationToken);
        if (marked > 0)
            return MarkProductStatus.Marked;

        return await db.CatalogItems.AnyAsync(item => item.Id == productId, cancellationToken)
            ? MarkProductStatus.Retired
            : MarkProductStatus.NotFound;
    }

    /// <summary>
    ///     Puts a product in run-out with what there is left to sell. Orders submitted from this moment come out of the
    ///     quantity, and those submitted before do not. When the product is in run-out already, this only corrects the
    ///     quantity that it began with, so what was ordered since still counts.
    /// </summary>
    /// <param name="unit">The unit that the quantity is in, which must be the product's.</param>
    /// <param name="bringBack">Whether to change a retired product too, which ends its retirement.</param>
    public Task<SetRunOutStatus> SetRunOutAsync(
        Guid productId,
        decimal quantity,
        UnitOfMeasure unit,
        bool bringBack = false,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(
            async cancellation =>
            {
                IQueryable<CatalogItem> stored = db.CatalogItems.Where(item => item.Id == productId);
                var product = await stored.Select(item => new { item.Unit, item.MarkedAs })
                    .SingleOrDefaultAsync(cancellation);
                if (product is null)
                    return SetRunOutStatus.NotFound;
                if (product.MarkedAs == ProductAvailability.Unavailable && !bringBack)
                    return SetRunOutStatus.Retired;
                if (product.Unit != unit)
                    return SetRunOutStatus.UnitChanged;

                if (product.MarkedAs != ProductAvailability.RunOut)
                {
                    // A pending order can still change, and then only what is added to it comes out of the quantity.
                    await db.LocationOrderLines
                        .Where(line => line.ProductId == productId && db.LocationOrders.Any(order =>
                            order.Id == line.OrderId &&
                            (order.State == LocationOrderState.Pending ||
                             order.State == LocationOrderState.Held ||
                             order.State == LocationOrderState.Accepted)))
                        .ExecuteUpdateAsync(
                            line => line.SetProperty(l => l.QuantityBeforeRunOut, l => l.Quantity), cancellation);
                    DateTimeOffset now = timeProvider.GetUtcNow();
                    await stored.ExecuteUpdateAsync(
                        item => item
                            .SetProperty(i => i.MarkedAs, ProductAvailability.RunOut)
                            .SetProperty(i => i.RunOutSinceUtc, now)
                            .SetProperty(i => i.ExpectedBack, (DateOnly?)null),
                        cancellation);
                }

                await stored.ExecuteUpdateAsync(
                    item => item.SetProperty(i => i.RunOutQuantity, quantity), cancellation);
                return SetRunOutStatus.Set;
            },
            cancellationToken);

    /// <summary>
    ///     Puts a product in an active restriction group, or in none when the id is null. A product whose group
    ///     has been archived can stay in it.
    /// </summary>
    public async Task<SetRestrictionGroupStatus> SetRestrictionGroupAsync(
        Guid productId, int? groupId, CancellationToken cancellationToken = default)
    {
        // One statement checks the group and saves, so a group archived a moment earlier takes no new product.
        int saved = await db.CatalogItems
            .Where(item => item.Id == productId)
            .Where(item => groupId == null || db.RestrictionGroups.Any(
                g => g.Id == groupId && (!g.IsArchived || item.RestrictionGroupId == g.Id)))
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.RestrictionGroupId, groupId), cancellationToken);
        if (saved > 0)
            return SetRestrictionGroupStatus.Set;

        return await db.CatalogItems.AnyAsync(item => item.Id == productId, cancellationToken)
            ? SetRestrictionGroupStatus.GroupNotAvailable
            : SetRestrictionGroupStatus.ProductNotFound;
    }

    /// <summary>
    ///     Marks or unmarks a product as watched by Head Office. An optional note is trimmed and kept only while
    ///     the product is watched. Returns false when the product does not exist.
    /// </summary>
    public async Task<bool> SetWatchedAsync(
        Guid productId, bool isWatched, string? note, CancellationToken cancellationToken = default)
    {
        string? cleaned = isWatched && !string.IsNullOrWhiteSpace(note) ? note.Trim() : null;
        return await db.CatalogItems
            .Where(item => item.Id == productId)
            .ExecuteUpdateAsync(
                item => item
                    .SetProperty(i => i.IsWatched, isWatched)
                    .SetProperty(i => i.WatchedNote, cleaned),
                cancellationToken) > 0;
    }
}

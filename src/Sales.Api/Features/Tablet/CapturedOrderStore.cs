using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Tablet;

/// <summary>A line of an order that a rep finished on a tablet.</summary>
/// <param name="UnitPrice">What one costs the customer. Zero for a line that the rep gives free of charge.</param>
/// <param name="Override">
///     The lower price that the rep gave, or null. The line can cost something else, when an offer or a quantity break is
///     better.
/// </param>
internal sealed record CapturedLine(
    Guid ProductId,
    decimal Quantity,
    UnitOfMeasure Unit,
    decimal UnitPrice,
    bool IsFree = false,
    PriceOverride? Override = null);

/// <summary>An order that a rep finished on a tablet, already checked by <see cref="CapturedOrderEndpoints" />.</summary>
/// <param name="SubmissionId">Chosen by the tablet, so that an order that it sends again is not saved twice.</param>
/// <param name="Captured">When the rep finished it, and the snapshot that it was priced from.</param>
/// <param name="CallSubmissionId">What the tablet called the call that the order was taken on, or null.</param>
/// <param name="Lines">Without the free rewards of offers.</param>
/// <param name="Offers">The offers that apply.</param>
internal sealed record CapturedOrder(
    Guid SubmissionId,
    OfflineCapture Captured,
    Guid? CallSubmissionId,
    IReadOnlyList<CapturedLine> Lines,
    IReadOnlyList<ReviewedOffer> Offers,
    IReadOnlyList<ReplacedProduct> Replaced,
    bool IsFlagged,
    string? FlagNote)
{
    /// <summary>
    ///     The submission id of the prospect that the rep took the order at, which decides its prices. Null for an order at
    ///     a location.
    /// </summary>
    public Guid? ProspectId { get; init; }
}

internal enum CapturedOrderStatus
{
    Saved,

    /// <summary>The snapshot that the order names is not the rep's, or the location was not in it.</summary>
    NotInSnapshot,

    /// <summary>The submission id was used already, for something else.</summary>
    SavedDifferently,

    /// <summary>
    ///     The snapshot does not lead to these prices and offers, or it did not let the rep order this. That is a fault in
    ///     the app, and no change on the server can cause it.
    /// </summary>
    DoesNotAddUp
}

internal readonly record struct CapturedOrderResult(CapturedOrderStatus Status, int? OrderId = null);

/// <summary>What the rep can tell the customer about an order that has just arrived.</summary>
/// <param name="CutOffAt">When it is accepted, in the reps' local time. Null when it no longer waits for that.</param>
/// <param name="OffSaleIds">The products that the cut-off will take off, because Head Office took them off sale.</param>
/// <param name="OversoldIds">
///     The products in run-out of which more is ordered now than there is. They stay on the order, and Head Office decides
///     who gets less once it is accepted.
/// </param>
internal sealed record CapturedOrderOutcome(
    int Id,
    DateTimeOffset? CutOffAt,
    IReadOnlyList<CaptureChange> Changes,
    IReadOnlyList<Guid> OffSaleIds,
    IReadOnlyList<Guid> OversoldIds)
{
    /// <summary>See <see cref="ProspectPlace.OwnLocationId" />. Null for an order that was not sent for a prospect.</summary>
    public int? LocationId { get; init; }
}

/// <summary>
///     Saves the orders that a rep finished on a tablet, at the prices and offers that they agreed there. An order is
///     submitted when it arrives, so it is accepted at the first cut-off after that.
/// </summary>
internal sealed class CapturedOrderStore(
    OrderingDbContext db,
    CoverageStore coverage,
    RepProductStore products,
    DraftOrderStore orders,
    OrderCutOff cutOff,
    TimeProvider timeProvider,
    SnapshotReader snapshots)
{
    private const int MaxAttempts = 5;

    /// <summary>
    ///     Saves an order, whatever happened to the location, the products, the prices and the rep's allowances since the
    ///     snapshot. Sending the same order again returns the first one.
    /// </summary>
    public async Task<CapturedOrderResult> SaveAsync(
        int locationId, string repId, CapturedOrder submission, CancellationToken cancellationToken = default)
    {
        if (await FindSavedAsync(locationId, repId, submission, cancellationToken) is { } saved)
            return saved;

        (CapturedOrderResult? failure, OrderSaveContext? context) =
            await TryLoadSaveContextAsync(locationId, repId, submission, cancellationToken);
        return failure ?? await SaveWithRetryAsync(context!, cancellationToken);
    }

    private async Task<(CapturedOrderResult? Failure, OrderSaveContext? Context)> TryLoadSaveContextAsync(
        int locationId, string repId, CapturedOrder submission, CancellationToken cancellationToken)
    {
        SnapshotEntry? snapshot = await snapshots.ReadAsync(db, submission.Captured.SnapshotId, repId, cancellationToken);
        if (snapshot?.Facts is not { } facts)
            return (new CapturedOrderResult(CapturedOrderStatus.NotInSnapshot), null);

        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset capturedAt = submission.Captured.Clamp(snapshot.TakenAtUtc, now);
        DateOnly day = BusinessCalendar.DayOf(capturedAt);
        if ((submission.ProspectId is { } prospectId
                ? facts.PricesAtProspect(prospectId, day)
                : facts.PricesAt(locationId, day)) is not { } prices)
            return (new CapturedOrderResult(CapturedOrderStatus.NotInSnapshot), null);

        Dictionary<Guid, RepProduct> sold = submission.Lines.Select(line => line.ProductId).Distinct()
            .Select(prices.Find)
            .OfType<RepProduct>()
            .ToDictionary(product => product.Id);
        decimal freeRemaining = SnapshotPrices.FreeOn(
            day, BusinessCalendar.ToLocal(snapshot.TakenAtUtc), facts.FreeRemaining, facts.FreePerMonth);
        if (!CouldOrder(submission.Lines, sold, freeRemaining))
            return (new CapturedOrderResult(CapturedOrderStatus.DoesNotAddUp), null);

        // One that the rep may no longer see is left out, as it is when they order on the website.
        Guid[] replacedIds = [.. submission.Replaced.Select(replaced => replaced.ProductId).Distinct()];
        HashSet<Guid> visible = replacedIds.Length == 0
            ? []
            : await products.VisibleTo(repId).Where(item => replacedIds.Contains(item.Id)).Select(item => item.Id)
                .ToHashSetAsync(cancellationToken);
        int? callId = submission.CallSubmissionId is { } callKey
            ? await db.Calls.Where(c => c.RepId == repId && c.SubmissionId == callKey && c.LocationId == locationId)
                .Select(c => (int?)c.Id)
                .SingleOrDefaultAsync(cancellationToken)
            : null;
        return (null, new OrderSaveContext(
            locationId, repId, submission, facts, prices, capturedAt, day, sold, visible, callId));
    }

    private async Task<CapturedOrderResult> SaveWithRetryAsync(
        OrderSaveContext context, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            db.ChangeTracker.Clear();
            DateTimeOffset now = timeProvider.GetUtcNow();
            LocationOrder order = BuildOrder(context);
            IEnumerable<BoughtLine> bought = context.Submission.Lines
                .Where(line => !line.IsFree)
                .Select(line => new BoughtLine(line.ProductId, line.Quantity, line.Unit, line.Override?.Price));
            if (DraftOrderStore.Fix(
                    order,
                    context.Sold,
                    context.Prices.ReadOfferInput(bought).FindOffers(),
                    context.Facts.DiscountPercent,
                    (lines, offers) => IsAgreed(context.Submission, lines, offers),
                    now) != DraftOrderStatus.Done)
                return new CapturedOrderResult(CapturedOrderStatus.DoesNotAddUp);

            // Another order that takes from the allowance at this moment must count this one.
            if (order.Lines.Any(line => line.IsFree))
                (await db.Reps.SingleAsync(rep => rep.Id == context.RepId, cancellationToken)).FreeRevision++;
            CapturedOrderResult? other = null;
            try
            {
                // Two copies of one submission can arrive together. The index lets one in, and the other finds it.
                return await db.TryInsertAsync(
                    order,
                    async () => (other = await FindSavedAsync(
                        context.LocationId, context.RepId, context.Submission, cancellationToken)) is not null,
                    cancellationToken)
                    ? new CapturedOrderResult(CapturedOrderStatus.Saved, order.Id)
                    : other!.Value;
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaxAttempts)
            {
                // Something else took from the allowance in between.
            }
        }
    }

    private static LocationOrder BuildOrder(OrderSaveContext context) => new()
    {
        SubmissionId = context.Submission.SubmissionId,
        SnapshotId = context.Submission.Captured.SnapshotId,
        LocationId = context.LocationId,
        RepId = context.RepId,
        CallId = context.CallId,
        State = LocationOrderState.Draft,
        CapturedAtUtc = context.CapturedAtUtc,
        IsFlagged = context.Submission.IsFlagged,
        FlagNote = context.Submission.FlagNote,
        Lines =
        [
            .. context.Submission.Lines.Select(line => new LocationOrderLine
            {
                ProductId = line.ProductId,
                IsFree = line.IsFree,
                GivenOn = line.IsFree ? context.Day : null,
                Quantity = line.Quantity,
                Unit = line.Unit,
                OverridePrice = line.Override?.Price,
                OverrideReason = line.Override?.Reason
            })
        ],
        Replacements =
        [
            .. context.Submission.Replaced.Distinct()
                .Where(replaced => context.VisibleReplaced.Contains(replaced.ProductId))
                .Select(replaced => new OrderReplacement
                {
                    ProductId = replaced.ProductId, ReplacementId = replaced.ReplacementId
                })
        ]
    };

    private static bool IsAgreed(
        CapturedOrder submission, IReadOnlyList<ReviewedLine> lines, IReadOnlyList<ReviewedOffer> offers) =>
        lines.ToHashSet().SetEquals(submission.Lines.Select(line =>
            new ReviewedLine(line.ProductId, line.Quantity, line.UnitPrice))) &&
        offers.ToHashSet().SetEquals(submission.Offers);

    /// <summary>Reads what became of a saved order, so that the rep can be told.</summary>
    public async Task<CapturedOrderOutcome> ReadOutcomeAsync(
        int orderId, string repId, CancellationToken cancellationToken = default)
    {
        var order = await db.LocationOrders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new
            {
                o.LocationId,
                o.State,
                o.SubmittedAtUtc,
                ProductIds = o.Lines.Select(line => line.ProductId).ToList(),
                HasFree = o.Lines.Any(line => line.IsFree)
            })
            .SingleAsync(cancellationToken);
        List<CaptureChange> changes = await ReadOrderChangesAsync(
            order.LocationId, repId, order.HasFree, cancellationToken);
        bool isWaiting = order.State == LocationOrderState.Pending;
        (Guid[] offSale, IReadOnlyList<Guid> oversold) = isWaiting
            ? await ReadPendingStockWarningsAsync(repId, [.. order.ProductIds.Distinct()], cancellationToken)
            : ([], []);
        return new CapturedOrderOutcome(
            orderId,
            isWaiting ? BusinessCalendar.ToLocal(cutOff.NextAfter(order.SubmittedAtUtc!.Value)) : null,
            changes,
            offSale,
            oversold);
    }

    private async Task<List<CaptureChange>> ReadOrderChangesAsync(
        int locationId, string repId, bool hasFree, CancellationToken cancellationToken)
    {
        List<CaptureChange> changes = [];
        if (!await coverage.IsAssignedAsync(locationId, repId, cancellationToken))
            changes.Add(CaptureChange.LocationReassigned);
        if (await db.IsClosedForGoodAsync(locationId, cancellationToken))
            changes.Add(CaptureChange.LocationClosed);
        if (hasFree && await orders.IsOverFreeAllowanceAsync(repId, cancellationToken))
            changes.Add(CaptureChange.OverFreeAllowance);
        return changes;
    }

    private async Task<(Guid[] OffSale, IReadOnlyList<Guid> Oversold)> ReadPendingStockWarningsAsync(
        string repId, Guid[] productIds, CancellationToken cancellationToken)
    {
        Guid[] offSale =
        [
            .. (await products.ReadAsync(repId, productIds, cancellationToken))
                .Where(product => product.IsRemovedAtCutOff)
                .Select(product => product.Id)
        ];
        List<Guid> oversold = await db.RunOutStocks()
            .Where(stock => productIds.Contains(stock.ProductId) && !offSale.Contains(stock.ProductId) &&
                stock.Remaining < 0m)
            .Select(stock => stock.ProductId)
            .ToListAsync(cancellationToken);
        return (offSale, oversold);
    }

    private sealed record OrderSaveContext(
        int LocationId,
        string RepId,
        CapturedOrder Submission,
        SnapshotFacts Facts,
        SnapshotPrices Prices,
        DateTimeOffset CapturedAtUtc,
        DateOnly Day,
        Dictionary<Guid, RepProduct> Sold,
        HashSet<Guid> VisibleReplaced,
        int? CallId);

    /// <summary>Whether the rep could see all of it then, and give what is free.</summary>
    private static bool CouldOrder(
        IReadOnlyList<CapturedLine> lines, Dictionary<Guid, RepProduct> sold, decimal freeRemaining) =>
        lines.All(line => sold.TryGetValue(line.ProductId, out RepProduct? product) &&
            (!line.IsFree || product.Availability == ProductAvailability.Discontinuing)) &&
        lines.Where(line => line.IsFree).Sum(line => line.Quantity) <= freeRemaining;

    /// <summary>
    ///     Finds an order that was sent before. A tablet sends one again only when the reply was lost, and never changes it
    ///     before that. By then the rep may have changed it on the website.
    /// </summary>
    private async Task<CapturedOrderResult?> FindSavedAsync(
        int locationId, string repId, CapturedOrder submission, CancellationToken cancellationToken)
    {
        var order = await db.LocationOrders.AsNoTracking()
            .Where(o => o.RepId == repId && o.SubmissionId == submission.SubmissionId)
            .Select(o => new { o.Id, o.LocationId, o.SnapshotId })
            .SingleOrDefaultAsync(cancellationToken);
        return order is null ? null
            : (order.LocationId, order.SnapshotId) == (locationId, submission.Captured.SnapshotId)
            ? new CapturedOrderResult(CapturedOrderStatus.Saved, order.Id)
            : new CapturedOrderResult(CapturedOrderStatus.SavedDifferently);
    }
}

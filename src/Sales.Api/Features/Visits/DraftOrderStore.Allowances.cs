using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.SelfService;

namespace Sales.Api.Features.Visits;

internal sealed partial class DraftOrderStore
{
    /// <summary>
    ///     Starts an order without a call, with a product that the rep gives free of charge. Starting it again with the
    ///     same submission id changes that line on the first one instead.
    /// </summary>
    public async Task<DraftOrderResult> StartFreeAsync(
        int locationId,
        string repId,
        Guid submissionId,
        OrderEntry entry,
        CancellationToken cancellationToken = default)
    {
        for (int attempt = 1; ; attempt++)
        {
            db.ChangeTracker.Clear();
            if (await FindStartedOrderAsync(repId, submissionId, cancellationToken) is { } started)
                return await SetFreeLineAsync(
                    locationId, repId, started, entry, cancellationToken: cancellationToken);
            if (!await CanDraftAsync(locationId, repId, cancellationToken))
                return new DraftOrderResult(DraftOrderStatus.Closed);

            var order = new LocationOrder
            {
                LocationId = locationId,
                RepId = repId,
                State = LocationOrderState.Draft,
                CapturedAtUtc = timeProvider.GetUtcNow(),
                SubmissionId = submissionId
            };
            DraftOrderStatus status = await GiveAsync(order, entry, cancellationToken);

            // A copy of this request can have started the order since, and used up the allowance with it.
            if (status == DraftOrderStatus.OverFreeAllowance && attempt < MaxAttempts &&
                await FindStartedOrderAsync(repId, submissionId, cancellationToken) is not null)
                continue;
            if (status != DraftOrderStatus.Done)
                return new DraftOrderResult(status);

            db.Add(order);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return new DraftOrderResult(DraftOrderStatus.Done, order.Id);
            }
            catch (DbUpdateException) when (attempt < MaxAttempts)
            {
                // Another order of the rep's took from the allowance first, or it was a copy of this request.
            }
        }
    }

    /// <summary>
    ///     Gives a product free of charge on an order, or changes how much. That applies at once, without approval, as a
    ///     line beside the one that the customer pays for, if there is one. Only a product that is being discontinued can
    ///     be given, within what the rep may give in a month. What is there can always go down.
    /// </summary>
    /// <param name="state">The state that the rep saw the order in, draft or pending.</param>
    public Task<DraftOrderResult> SetFreeLineAsync(
        int locationId,
        string repId,
        int orderId,
        OrderEntry entry,
        LocationOrderState state = LocationOrderState.Draft,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(
            locationId, repId, orderId, state, (order, _) => GiveAsync(order, entry, cancellationToken), cancellationToken);

    /// <summary>
    ///     Takes back what the rep gives of a product free of charge, which they can give again at once. Doing it again
    ///     changes nothing. A submitted order keeps its last line.
    /// </summary>
    /// <param name="state">The state that the rep saw the order in, draft or pending.</param>
    public Task<DraftOrderResult> RemoveFreeLineAsync(
        int locationId,
        string repId,
        int orderId,
        Guid productId,
        LocationOrderState state = LocationOrderState.Draft,
        CancellationToken cancellationToken = default) =>
        ChangeAsync(locationId, repId, orderId, state, (order, _) =>
        {
            if (FindLine(order, productId, isFree: true) is { } line)
            {
                if (state == LocationOrderState.Pending && CountLines(order) == 1)
                    return Task.FromResult(DraftOrderStatus.LastLine);
                order.Lines.Remove(line);
            }

            return Task.FromResult(DraftOrderStatus.Done);
        }, cancellationToken);

    /// <summary>
    ///     Gives a product free of charge on an order that is being changed, or changes how much. Giving more takes the
    ///     whole line out of this month's allowance, and giving less leaves it in the month that it was given in.
    /// </summary>
    private async Task<DraftOrderStatus> GiveAsync(
        LocationOrder order, OrderEntry entry, CancellationToken cancellationToken)
    {
        if (await FindVisibleAsync(order.LocationId, order.RepId, entry.ProductId, cancellationToken) is not { } product)
            return DraftOrderStatus.ProductUnavailable;

        bool isSubmitted = order.State == LocationOrderState.Pending;
        LocationOrderLine? line = FindLine(order, entry.ProductId, isFree: true);
        bool givesMore = line is null || entry.Unit != line.Unit || entry.Quantity > line.Quantity;
        if (givesMore && product.Availability != ProductAvailability.Discontinuing)
            return DraftOrderStatus.NotDiscontinuing;

        ProductMeasure measure = isSubmitted && line is not null ? MeasureOf(line, product) : product.Measure;
        if (CheckQuantity(entry, measure) is { } refusal)
            return refusal;
        if (line is null && CountLines(order) >= CallLimits.MaxOrderLines)
            return DraftOrderStatus.Full;
        if (line is null && isSubmitted && HasOtherUnit(order, entry))
            return DraftOrderStatus.Changed;

        DateOnly? givenOn = line?.GivenOn;
        if (givesMore)
        {
            // Loading the rep before adding up makes saving fail when another order takes from the allowance meanwhile.
            Rep rep = await db.Reps.SingleAsync(r => r.Id == order.RepId, cancellationToken);
            decimal onOthers = await FreeThisMonth(order.RepId!)
                .Where(l => l.OrderId != order.Id || l.ProductId != entry.ProductId)
                .SumAsync(l => l.Quantity, cancellationToken);
            if (entry.Quantity > rep.FreePerMonth - onOthers)
                return DraftOrderStatus.OverFreeAllowance;
            rep.FreeRevision++;
            givenOn = Today;
        }

        if (line is not null)
            (line.Quantity, line.Unit, line.GivenOn) = (entry.Quantity, entry.Unit, givenOn);
        else
            order.Lines.Add(new LocationOrderLine
            {
                ProductId = entry.ProductId,
                IsFree = true,
                GivenOn = givenOn,
                Quantity = entry.Quantity,
                Unit = entry.Unit,
                UnitPrice = isSubmitted ? 0m : null
            });
        return DraftOrderStatus.Done;
    }

    private DateOnly Today => new BusinessCalendar(timeProvider).Today;

    private DateOnly FirstOfMonth => new(Today.Year, Today.Month, 1);

    /// <summary>Reads what a rep may take off and give, and how much of the latter is left in this month.</summary>
    public async Task<(Allowances Allowances, decimal FreeRemaining)> ReadAllowancesAsync(
        string repId, CancellationToken cancellationToken = default)
    {
        Allowances allowances = await db.Reps.Where(rep => rep.Id == repId)
            .Select(rep => new Allowances(rep.DiscountPercent, rep.FreePerMonth))
            .SingleOrDefaultAsync(cancellationToken);
        decimal given = await FreeThisMonth(repId).SumAsync(line => line.Quantity, cancellationToken);
        return (allowances, Math.Max(0m, allowances.FreePerMonth - given));
    }

    /// <summary>Whether a rep gave more this month than they may. Only an order from a tablet can cause that.</summary>
    public async Task<bool> IsOverFreeAllowanceAsync(string repId, CancellationToken cancellationToken = default) =>
        await FreeThisMonth(repId).SumAsync(line => line.Quantity, cancellationToken) >
        await db.Reps.Where(rep => rep.Id == repId).Select(rep => rep.FreePerMonth).SingleAsync(cancellationToken);

    /// <summary>
    ///     What a rep gave free of charge this month, on drafts too. It is worked out each time, so whatever leaves an
    ///     order, or is on one that is cancelled, can be given again at once.
    /// </summary>
    private IQueryable<LocationOrderLine> FreeThisMonth(string repId)
    {
        DateOnly from = FirstOfMonth;
        return db.LocationOrderLines.Where(line => line.IsFree && line.GivenOn >= from &&
            db.LocationOrders.Any(order => order.Id == line.OrderId && order.RepId == repId &&
                order.State != LocationOrderState.Cancelled && order.State != LocationOrderState.Rejected));
    }
}

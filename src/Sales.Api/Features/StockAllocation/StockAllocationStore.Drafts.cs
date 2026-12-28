using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.StockAllocation;

internal sealed partial class StockAllocationStore
{
    public async Task<SaveDraftResult> SaveDraftAsync(
        Guid productId,
        string userId,
        IReadOnlyCollection<ReleaseAllocationEntry> entries,
        IReadOnlyCollection<int>? includeIncomingIds = null,
        CancellationToken cancellationToken = default)
    {
        var item = await db.CatalogItems.AsNoTracking()
            .Where(i => i.Id == productId)
            .Select(i => new { i.Id, i.Unit })
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
            return new SaveDraftResult(SaveDraftStatus.NotFound);

        if (item.Unit == UnitOfMeasure.Each && entries.Any(e => !decimal.IsInteger(e.Quantity)))
            return new SaveDraftResult(
                SaveDraftStatus.NotWhole, ErrorMessage: "Enter a whole number for a product sold as Each.");

        AllocationView view = (await LoadAllocationAsync(
            productId, includeIncomingIds, ignoreDraft: true, rankBlockers: false, cancellationToken))!;
        Dictionary<int, decimal> requested = RequestedByOrder(entries);
        Dictionary<int, decimal> waitingByOrder = view.Orders.ToDictionary(o => o.OrderId, o => o.Outstanding);

        foreach (var (orderId, qty) in requested)
        {
            if (qty > waitingByOrder.GetValueOrDefault(orderId))
                return new SaveDraftResult(
                    SaveDraftStatus.ExceedsWaiting,
                    ErrorMessage: $"Order {orderId} cannot have more than its current waiting quantity allocated.");
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        AllocationDraft? draft = await db.AllocationDrafts
            .Include(d => d.Lines)
            .Include(d => d.IncludedIncoming)
            .AsSplitQuery()
            .SingleOrDefaultAsync(d => d.ProductId == productId, cancellationToken);
        if (draft is null)
        {
            draft = new AllocationDraft
            {
                ProductId = productId,
                SavedAtUtc = now,
                SavedById = userId,
                Revision = 1
            };
            db.AllocationDrafts.Add(draft);
        }
        else
        {
            draft.SavedAtUtc = now;
            draft.SavedById = userId;
            draft.Revision++;
            draft.Lines.Clear();
            draft.IncludedIncoming.Clear();
        }

        foreach (AllocationWaitingOrder order in view.Orders)
        {
            draft.Lines.Add(new AllocationDraftLine
            {
                ProductId = productId,
                OrderId = order.OrderId,
                AllocatedQuantity = requested.GetValueOrDefault(order.OrderId)
            });
        }

        foreach (int incomingId in view.IncludedIncomingIds)
        {
            draft.IncludedIncoming.Add(new AllocationDraftIncoming
            {
                ProductId = productId,
                IncomingStockId = incomingId
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        return new SaveDraftResult(
            SaveDraftStatus.Saved,
            new SavedAllocationDraft(productId, BusinessCalendar.ToLocal(now), draft.Revision));
    }

    public async Task<bool> DiscardDraftAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        bool exists = await db.CatalogItems.AsNoTracking().AnyAsync(i => i.Id == productId, cancellationToken);
        if (!exists)
            return false;

        AllocationDraft? draft = await db.AllocationDrafts
            .SingleOrDefaultAsync(d => d.ProductId == productId, cancellationToken);
        if (draft is not null)
        {
            db.AllocationDrafts.Remove(draft);
            await db.SaveChangesAsync(cancellationToken);
        }

        return true;
    }
}

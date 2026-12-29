using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.StockAllocation;

/// <summary>Saves and discards in-progress draft stock allocations per product.</summary>
internal sealed class AllocationDraftStore(
    OrderingDbContext db,
    AllocationViewService views,
    TimeProvider timeProvider)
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
        if (StockQuantityCalculator.HasInvalidWholeUnit(item.Unit, entries))
            return new SaveDraftResult(
                SaveDraftStatus.NotWhole, ErrorMessage: "Enter a whole number for a product sold as Each.");

        AllocationView view = (await views.LoadAllocationAsync(
            productId, includeIncomingIds, ignoreDraft: true, rankBlockers: false, cancellationToken))!;
        Dictionary<int, decimal> requested = StockQuantityCalculator.RequestedByOrder(entries);
        if (ValidateDraftEntries(requested, view) is { } failure)
            return failure;

        DateTimeOffset now = timeProvider.GetUtcNow();
        int revision = await UpsertDraftAsync(productId, userId, view, requested, now, cancellationToken);
        return new SaveDraftResult(
            SaveDraftStatus.Saved,
            new SavedAllocationDraft(productId, BusinessCalendar.ToLocal(now), revision));
    }

    public async Task<bool> DiscardDraftAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        if (!await db.CatalogItems.AsNoTracking().AnyAsync(i => i.Id == productId, cancellationToken))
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

    private static SaveDraftResult? ValidateDraftEntries(Dictionary<int, decimal> requested, AllocationView view)
    {
        Dictionary<int, decimal> waitingByOrder = view.Orders.ToDictionary(o => o.OrderId, o => o.Outstanding);
        foreach ((int orderId, decimal qty) in requested)
            if (qty > waitingByOrder.GetValueOrDefault(orderId))
                return new SaveDraftResult(
                    SaveDraftStatus.ExceedsWaiting,
                    ErrorMessage: $"Order {orderId} cannot have more than its current waiting quantity allocated.");

        return null;
    }

    private async Task<int> UpsertDraftAsync(
        Guid productId,
        string userId,
        AllocationView view,
        Dictionary<int, decimal> requested,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        AllocationDraft? draft = await db.AllocationDrafts
            .Include(d => d.Lines)
            .Include(d => d.IncludedIncoming)
            .AsSplitQuery()
            .SingleOrDefaultAsync(d => d.ProductId == productId, cancellationToken);
        if (draft is null)
        {
            draft = new AllocationDraft { ProductId = productId, SavedAtUtc = now, SavedById = userId, Revision = 1 };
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
            draft.Lines.Add(new AllocationDraftLine
            {
                ProductId = productId, OrderId = order.OrderId, AllocatedQuantity = requested.GetValueOrDefault(order.OrderId)
            });
        foreach (int incomingId in view.IncludedIncomingIds)
            draft.IncludedIncoming.Add(new AllocationDraftIncoming { ProductId = productId, IncomingStockId = incomingId });

        await db.SaveChangesAsync(cancellationToken);
        return draft.Revision;
    }
}

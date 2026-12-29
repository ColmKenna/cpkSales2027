using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.StockAllocation;

/// <summary>Tracks Head Office's recorded warehouse stock and incoming deliveries per product.</summary>
internal sealed class ProductStockStore(OrderingDbContext db, TimeProvider timeProvider)
{
    public async Task<ProductStockState?> FindStockAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var item = await db.CatalogItems.AsNoTracking()
            .Where(i => i.Id == productId)
            .Select(i => new { i.Id, i.Sku, i.Name, i.Unit, i.MarkedAs })
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
            return null;

        var stock = await db.ProductStocks.AsNoTracking()
            .Where(s => s.ProductId == productId)
            .Select(s => new { s.OnHand, s.UpdatedAtUtc, s.Revision })
            .SingleOrDefaultAsync(cancellationToken);
        var incomingRows = await db.IncomingStocks.AsNoTracking()
            .Where(i => i.ProductId == productId && i.RemovedAtUtc == null)
            .OrderBy(i => i.ExpectedOn)
            .ThenBy(i => i.Id)
            .Select(i => new { i.Id, i.Quantity, i.ExpectedOn, i.Note, i.RecordedAtUtc })
            .ToListAsync(cancellationToken);
        Dictionary<Guid, OutstandingSummary> outstanding = await StockShortfallQueryService.ReadAcceptedOutstandingAsync(
            db, new Dictionary<Guid, UnitOfMeasure> { [productId] = item.Unit }, cancellationToken);
        outstanding.TryGetValue(productId, out OutstandingSummary? summary);

        return new ProductStockState(
            item.Id,
            item.Sku,
            item.Name,
            item.Unit,
            stock?.OnHand,
            stock is null ? null : BusinessCalendar.ToLocal(stock.UpdatedAtUtc),
            stock?.Revision ?? 0)
        {
            TotalOutstanding = summary?.Total ?? 0m,
            WaitingOrderCount = summary?.OrderCount ?? 0,
            IsRunOut = item.MarkedAs == ProductAvailability.RunOut,
            Incoming =
            [
                .. incomingRows.Select(i => new IncomingDelivery(
                    i.Id, i.Quantity, item.Unit, i.ExpectedOn, i.Note, BusinessCalendar.ToLocal(i.RecordedAtUtc)))
            ]
        };
    }

    public async Task<SetOnHandResult> SetOnHandAsync(
        Guid productId, decimal onHand, string userId, CancellationToken cancellationToken = default)
    {
        var item = await db.CatalogItems.AsNoTracking()
            .Where(i => i.Id == productId)
            .Select(i => new { i.Id, i.Unit })
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
            return new SetOnHandResult(SetOnHandStatus.NotFound);
        if (StockQuantityCalculator.IsInvalidWholeUnit(item.Unit, onHand))
            return new SetOnHandResult(SetOnHandStatus.NotWhole);

        DateTimeOffset now = timeProvider.GetUtcNow();
        ProductStock? stock = await db.ProductStocks.SingleOrDefaultAsync(s => s.ProductId == productId, cancellationToken);
        if (stock is null)
            db.ProductStocks.Add(new ProductStock
            {
                ProductId = productId, OnHand = onHand, UpdatedAtUtc = now, UpdatedById = userId, Revision = 1
            });
        else
            (stock.OnHand, stock.UpdatedAtUtc, stock.UpdatedById, stock.Revision) =
                (onHand, now, userId, stock.Revision + 1);

        await db.SaveChangesAsync(cancellationToken);
        return new SetOnHandResult(SetOnHandStatus.Saved, await FindStockAsync(productId, cancellationToken));
    }

    public async Task<AddIncomingResult> AddIncomingAsync(
        Guid productId,
        decimal quantity,
        DateOnly expectedOn,
        string? note,
        string userId,
        CancellationToken cancellationToken = default)
    {
        var item = await db.CatalogItems.AsNoTracking()
            .Where(i => i.Id == productId)
            .Select(i => new { i.Id, i.Unit })
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
            return new AddIncomingResult(AddIncomingStatus.NotFound);
        if (StockQuantityCalculator.IsInvalidWholeUnit(item.Unit, quantity))
            return new AddIncomingResult(AddIncomingStatus.NotWhole);

        DateTimeOffset now = timeProvider.GetUtcNow();
        var delivery = new IncomingStock
        {
            ProductId = productId,
            Quantity = quantity,
            ExpectedOn = expectedOn,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            RecordedAtUtc = now,
            RecordedById = userId
        };
        db.IncomingStocks.Add(delivery);
        await db.SaveChangesAsync(cancellationToken);
        return new AddIncomingResult(
            AddIncomingStatus.Saved,
            new IncomingDelivery(
                delivery.Id, delivery.Quantity, item.Unit, delivery.ExpectedOn, delivery.Note, BusinessCalendar.ToLocal(now)));
    }

    public async Task<bool> RemoveIncomingAsync(
        Guid productId, int incomingId, CancellationToken cancellationToken = default)
    {
        IncomingStock? delivery = await db.IncomingStocks.SingleOrDefaultAsync(
            i => i.Id == incomingId && i.ProductId == productId && i.RemovedAtUtc == null, cancellationToken);
        if (delivery is null)
            return false;

        delivery.RemovedAtUtc = timeProvider.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}

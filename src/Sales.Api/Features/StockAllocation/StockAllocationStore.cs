using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.StockAllocation;

internal sealed record IncomingDelivery(
    int Id, decimal Quantity, UnitOfMeasure Unit, DateOnly ExpectedOn, string? Note, DateTimeOffset RecordedAt);

internal enum AddIncomingStatus
{
    Saved,
    NotFound,
    NotWhole
}

internal sealed record AddIncomingResult(AddIncomingStatus Status, IncomingDelivery? Delivery = null);

internal sealed record ProductStockState(
    Guid ProductId,
    string Sku,
    string Name,
    UnitOfMeasure Unit,
    decimal? OnHand,
    DateTimeOffset? UpdatedAt,
    int Revision)
{
    public decimal TotalOutstanding { get; init; }
    public int WaitingOrderCount { get; init; }
    public bool IsRunOut { get; init; }
    public IReadOnlyList<IncomingDelivery> Incoming { get; init; } = [];
}

internal sealed record StockShortfallProduct(
    Guid ProductId,
    string Sku,
    string Name,
    decimal ShortBy,
    decimal Demand,
    decimal OnHand,
    UnitOfMeasure Unit,
    bool IsRouted);

internal sealed record ShortProductSummary(
    Guid ProductId,
    string Sku,
    string Name,
    UnitOfMeasure Unit,
    decimal TotalOutstanding,
    decimal OnHand,
    decimal ShortBy,
    int WaitingOrderCount,
    DateTimeOffset OldestWaitingAt,
    bool IsRunOut)
{
    public decimal IncomingTotal { get; init; }
    public DateOnly? NextIncomingOn { get; init; }
    public bool HasDraft { get; init; }
    public DateTimeOffset? DraftSavedAt { get; init; }
}

internal sealed record AllocationWaitingOrder(
    int OrderId,
    int Revision,
    string Customer,
    string Location,
    string Town,
    string RepName,
    DateTimeOffset WaitingAt,
    decimal Outstanding,
    decimal ProposedQuantity,
    bool IsSoleBlocker,
    bool WasPassedOver,
    bool IsLocationClosed)
{
    public decimal? DraftQuantity { get; init; }
    public bool IsNewSinceDraft { get; init; }
}

internal sealed record AllocationView(
    Guid ProductId,
    string Sku,
    string Name,
    UnitOfMeasure Unit,
    bool IsRunOut,
    decimal? RecordedOnHand,
    decimal EffectiveOnHand,
    decimal TotalOutstanding,
    decimal ShortBy,
    IReadOnlyList<IncomingDelivery> Incoming,
    IReadOnlyList<int> IncludedIncomingIds,
    decimal PoolAvailable,
    int CompleteOrderCount,
    int StillShortOrderCount,
    IReadOnlyList<AllocationWaitingOrder> Orders)
{
    public bool HasDraft { get; init; }
    public DateTimeOffset? DraftSavedAt { get; init; }
    public int NewOrdersSinceDraftCount { get; init; }
    public decimal AllocatedTotal { get; init; }
    public bool IsOverAllocated { get; init; }
}

internal enum SaveDraftStatus
{
    Saved,
    NotFound,
    NotWhole,
    ExceedsWaiting
}

internal sealed record SavedAllocationDraft(Guid ProductId, DateTimeOffset SavedAt, int Revision);

internal sealed record SaveDraftResult(
    SaveDraftStatus Status, SavedAllocationDraft? Draft = null, string? ErrorMessage = null);

internal sealed record OrderLineDemand(
    Guid ProductId,
    string Sku,
    string Name,
    decimal Quantity,
    UnitOfMeasure Unit,
    ProductAvailability MarkedAs,
    UnitOfMeasure ProductUnit);

internal enum SetOnHandStatus
{
    Saved,
    NotFound,
    NotWhole
}

internal sealed record SetOnHandResult(SetOnHandStatus Status, ProductStockState? Stock = null);

internal sealed record ReleaseAllocationEntry(int OrderId, decimal Quantity);

[JsonConverter(typeof(JsonStringEnumConverter<ReleaseExceptionKind>))]
internal enum ReleaseExceptionKind
{
    OverAllocated,
    RunOutCapExceeded,
    LocationClosed,
    ExceedsWaiting,
    NothingToRelease
}

internal sealed record ReleaseException(ReleaseExceptionKind Kind, string Message, int? OrderId = null);

internal sealed record ReleasePreviewLine(
    int OrderId,
    string Customer,
    string Location,
    string Town,
    decimal Waiting,
    decimal ToRelease,
    decimal RemainingWaiting,
    bool IsLocationClosed,
    bool WillBePassedOver);

internal sealed record ReleaseAllocationPreview(
    Guid ProductId,
    string Sku,
    string Name,
    UnitOfMeasure Unit,
    bool IsRunOut,
    decimal? RunOutRemainingCap,
    decimal PoolAvailable,
    decimal TotalReleasing,
    decimal PoolRemaining,
    int CompletingCount,
    int PartialCount,
    int PassedOverCount,
    IReadOnlyList<int> IncludedIncomingIds,
    int? SingleOrderId,
    IReadOnlyList<ReleasePreviewLine> Lines,
    IReadOnlyList<ReleaseException> Exceptions)
{
    public bool CanRelease => Exceptions.Count == 0 && TotalReleasing > 0m;
}

internal enum ReleaseAllocationStatus
{
    Released,
    NotFound,
    Blocked,
    NotWhole
}

internal sealed record ReleaseAllocationResult(
    ReleaseAllocationStatus Status,
    int? ReleaseId = null,
    decimal TotalReleased = 0m,
    ReleaseAllocationPreview? Preview = null);

/// <summary>
///     Tracks Head Office's recorded warehouse stock and computes the live Stock Allocation shortfall pool across
///     Accepted orders (plus open-demand previews for Pending/Held orders).
/// </summary>
internal sealed partial class StockAllocationStore(OrderingDbContext db, TimeProvider timeProvider)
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
        Dictionary<Guid, OutstandingSummary> outstanding = await ReadAcceptedOutstandingAsync(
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
            .Select(i => new { i.Id, i.Sku, i.Name, i.Unit })
            .SingleOrDefaultAsync(cancellationToken);
        if (item is null)
            return new SetOnHandResult(SetOnHandStatus.NotFound);

        if (item.Unit == UnitOfMeasure.Each && !decimal.IsInteger(onHand))
            return new SetOnHandResult(SetOnHandStatus.NotWhole);

        DateTimeOffset now = timeProvider.GetUtcNow();
        ProductStock? stock = await db.ProductStocks.SingleOrDefaultAsync(s => s.ProductId == productId, cancellationToken);
        if (stock is null)
        {
            stock = new ProductStock
            {
                ProductId = productId,
                OnHand = onHand,
                UpdatedAtUtc = now,
                UpdatedById = userId,
                Revision = 1
            };
            db.ProductStocks.Add(stock);
        }
        else
        {
            stock.OnHand = onHand;
            stock.UpdatedAtUtc = now;
            stock.UpdatedById = userId;
            stock.Revision++;
        }

        await db.SaveChangesAsync(cancellationToken);
        return new SetOnHandResult(
            SetOnHandStatus.Saved, await FindStockAsync(productId, cancellationToken));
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

        if (item.Unit == UnitOfMeasure.Each && !decimal.IsInteger(quantity))
            return new AddIncomingResult(AddIncomingStatus.NotWhole);

        DateTimeOffset now = timeProvider.GetUtcNow();
        string? cleanedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        var delivery = new IncomingStock
        {
            ProductId = productId,
            Quantity = quantity,
            ExpectedOn = expectedOn,
            Note = cleanedNote,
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
        IncomingStock? delivery = await db.IncomingStocks
            .SingleOrDefaultAsync(
                i => i.Id == incomingId && i.ProductId == productId && i.RemovedAtUtc == null,
                cancellationToken);
        if (delivery is null)
            return false;

        delivery.RemovedAtUtc = timeProvider.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}

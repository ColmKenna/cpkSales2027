using System.Text.Json.Serialization;
using Sales.Api.Features.Catalog;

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

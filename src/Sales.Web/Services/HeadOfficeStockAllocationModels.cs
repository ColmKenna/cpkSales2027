using System.Globalization;

namespace Sales.Web.Services;

public sealed record ShortProductSummaryDto(
    Guid ProductId,
    string Sku,
    string Name,
    string Unit,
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

    public string WaitingOrdersText => WaitingOrderCount == 1
        ? "1 waiting Order"
        : $"{WaitingOrderCount} waiting Orders";

    public string SummaryText =>
        $"{Units.Describe(TotalOutstanding, Unit)} outstanding · {Units.Describe(OnHand, Unit)} on hand · short by {Units.Describe(ShortBy, Unit)}";

    public string? IncomingText => IncomingTotal > 0m
        ? $"{Units.Describe(IncomingTotal, Unit)} incoming" +
          (NextIncomingOn is { } next ? $" (next {next.ToString("d MMM", CultureInfo.InvariantCulture)})" : null)
        : null;
}

public sealed record ShortProductQueueDto(int Count, ShortProductSummaryDto[] Items);

public sealed record IncomingDeliveryDto(
    int Id, decimal Quantity, string Unit, DateOnly ExpectedOn, string? Note, DateTimeOffset RecordedAt);

public sealed record RemovedIncomingDto(int Id);

public sealed record ProductStockStateDto(
    Guid ProductId,
    string Sku,
    string Name,
    string Unit,
    decimal? OnHand,
    DateTimeOffset? UpdatedAt,
    int Revision)
{
    public decimal TotalOutstanding { get; init; }
    public int WaitingOrderCount { get; init; }
    public bool IsRunOut { get; init; }
    public IncomingDeliveryDto[] Incoming { get; init; } = [];

    public decimal TotalIncoming => Incoming.Sum(d => d.Quantity);

    public decimal ShortBy => OnHand is { } onHand ? Math.Max(0m, TotalOutstanding - onHand) : 0m;

    public decimal AvailableWithIncoming => (OnHand ?? 0m) + TotalIncoming;

    public string WaitingOrdersText => WaitingOrderCount == 1
        ? "1 waiting Order"
        : $"{WaitingOrderCount} waiting Orders";
}

public sealed record AllocationWaitingOrderDto(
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
    public decimal EffectiveQuantity => DraftQuantity ?? ProposedQuantity;
}

public sealed record AllocationViewDto(
    Guid ProductId,
    string Sku,
    string Name,
    string Unit,
    bool IsRunOut,
    decimal? RecordedOnHand,
    decimal EffectiveOnHand,
    decimal TotalOutstanding,
    decimal ShortBy,
    IncomingDeliveryDto[] Incoming,
    int[] IncludedIncomingIds,
    decimal PoolAvailable,
    int CompleteOrderCount,
    int StillShortOrderCount,
    AllocationWaitingOrderDto[] Orders)
{
    public bool HasDraft { get; init; }
    public DateTimeOffset? DraftSavedAt { get; init; }
    public int NewOrdersSinceDraftCount { get; init; }
    public decimal AllocatedTotal { get; init; }
    public bool IsOverAllocated { get; init; }

    public static string FormatOrdersSummary(int complete, int stillShort) =>
        $"{(complete == 1 ? "1 order complete" : $"{complete} orders complete")}, {stillShort} still short";
}

public sealed record SavedAllocationDraftDto(Guid ProductId, DateTimeOffset SavedAt, int Revision);

public sealed record DiscardedAllocationDraftDto(Guid ProductId);

public sealed record ReleaseAllocationEntryDto(int OrderId, decimal Quantity);

public sealed record ReleaseExceptionDto(string Kind, string Message, int? OrderId = null);

public sealed record ReleasePreviewLineDto(
    int OrderId,
    string Customer,
    string Location,
    string Town,
    decimal Waiting,
    decimal ToRelease,
    decimal RemainingWaiting,
    bool IsLocationClosed,
    bool WillBePassedOver);

public sealed record ReleaseAllocationPreviewDto(
    Guid ProductId,
    string Sku,
    string Name,
    string Unit,
    bool IsRunOut,
    decimal? RunOutRemainingCap,
    decimal PoolAvailable,
    decimal TotalReleasing,
    decimal PoolRemaining,
    int CompletingCount,
    int PartialCount,
    int PassedOverCount,
    int[] IncludedIncomingIds,
    int? SingleOrderId,
    ReleasePreviewLineDto[] Lines,
    ReleaseExceptionDto[] Exceptions)
{
    public bool CanRelease => Exceptions.Length == 0 && TotalReleasing > 0m;
}

public sealed record ReleaseOutcomeDto(
    bool Released, int? ReleaseId, decimal TotalReleased, ReleaseAllocationPreviewDto? Preview);

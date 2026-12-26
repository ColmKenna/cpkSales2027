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

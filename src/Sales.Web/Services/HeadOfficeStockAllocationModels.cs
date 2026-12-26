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
    public string WaitingOrdersText => WaitingOrderCount == 1
        ? "1 waiting Order"
        : $"{WaitingOrderCount} waiting Orders";

    public string SummaryText =>
        $"{Units.Describe(TotalOutstanding, Unit)} outstanding · {Units.Describe(OnHand, Unit)} on hand · short by {Units.Describe(ShortBy, Unit)}";
}

public sealed record ShortProductQueueDto(int Count, ShortProductSummaryDto[] Items);

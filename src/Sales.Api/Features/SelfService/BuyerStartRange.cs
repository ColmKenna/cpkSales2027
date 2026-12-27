namespace Sales.Api.Features.SelfService;

/// <summary>
///     The agreed range that a buyer wants to see first when they order for several branches of a chain. It counts only
///     while the range is still one of those that <see cref="Visits.RepProductStore.ReadAgreedRangesAsync" /> lists.
/// </summary>
internal sealed class BuyerStartRange
{
    public required int ContactId { get; init; }
    public required int MasterLocationId { get; init; }
    public required int RangeId { get; set; }
}

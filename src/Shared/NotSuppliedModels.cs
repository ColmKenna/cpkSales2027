namespace Sales;

public sealed record SavedProductDto(string Sku, string Name);

/// <summary>A line that was taken off an order at its cut-off.</summary>
/// <param name="Product">Null when the signed-in rep may not see it. Head Office sees every product.</param>
/// <param name="Reason">NoActiveRange or Retired, or OnlyRewardLeft for the free reward of an offer.</param>
public sealed record NotSuppliedLineDto(
    Guid ProductId, SavedProductDto? Product, decimal Quantity, string Unit, string Reason)
{
    /// <summary>Whether it was free of charge.</summary>
    public bool IsFree { get; init; }

    /// <summary>Whether it was the free reward of an offer.</summary>
    public bool IsReward { get; init; }

    /// <summary>Such as "3 not supplied: retired".</summary>
    public string Text =>
        $"{Units.Describe(Quantity, Unit)}{(IsReward ? " free with an offer" : IsFree ? " free of charge" : null)} not supplied: " +
        Reason switch
        {
            "Retired" => "retired",
            "OnlyRewardLeft" => "nothing else on the Order could be supplied",
            _ => "no longer in an active Range"
        };
}

/// <summary>An order that lost products at its cut-off.</summary>
/// <param name="RemovedAt">When that was. A call at the location after it settles the order.</param>
/// <param name="ToldAt">When the rep said that they told the customer, or null while they have not.</param>
public sealed record NotSuppliedOrderDto(
    RecordedOrderDto Order,
    int LocationId,
    string Location,
    string Customer,
    string Town,
    DateTimeOffset RemovedAt,
    DateTimeOffset? ToldAt,
    NotSuppliedLineDto[] Lines)
{
    /// <summary>How many orders the rep still has to tell the customer about, such as "1 Order to tell the customer about".</summary>
    public static string CountToTell(IEnumerable<NotSuppliedOrderDto> orders) => orders.Count(order => order.ToldAt is null) switch
    {
        0 => "No Orders left to tell customers about",
        1 => "1 Order to tell the customer about",
        var count => $"{count} Orders to tell customers about"
    };
}

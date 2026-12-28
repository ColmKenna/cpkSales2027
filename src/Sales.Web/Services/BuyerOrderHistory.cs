namespace Sales.Web.Services;

/// <summary>An order in the customer's history, as it is now.</summary>
/// <param name="Despatched">How much was sent, as in <see cref="DespatchProgressNames" />.</param>
/// <param name="CutOffAt">When it is processed. Null once its cut-off has passed, and when it is on hold.</param>
/// <param name="IsOwn">Whether the signed-in customer placed it.</param>
/// <param name="Colleague">The colleague who placed it. Null for their own order and for one that a rep took.</param>
/// <param name="Products">How many products are on it. Zero unless some of it was sent and some was not.</param>
/// <param name="Outstanding">How many of them were not sent in full yet.</param>
public sealed record HistoryOrder(
    int Id,
    int LocationId,
    string Location,
    string Town,
    string State,
    string Despatched,
    DateTimeOffset PlacedAt,
    DateTimeOffset? CutOffAt,
    bool IsOwn,
    string? Colleague,
    int Products,
    int Outstanding)
{
    public string StateName => BuyerOrderText.DescribeState(State, Despatched, CutOffAt is not null);

    /// <summary>What to add to the state, or null.</summary>
    public string? MoreText => CutOffAt is { } at ? $"We process it on {BuyerOrder.DescribeCutOff(at)}"
        : Products > 0 ? $"{Outstanding} of {(Products == 1 ? "1 product" : $"{Products} products")} outstanding"
        : null;

    public string PlacerText => BuyerOrderText.DescribePlacer(IsOwn, Colleague);
}

/// <summary>One order, or those for several branches that were made together.</summary>
/// <param name="TogetherId">Null for one order.</param>
public sealed record HistoryEntry(int? TogetherId, HistoryOrder[] Orders)
{
    /// <summary>When the last of them was placed.</summary>
    public DateTimeOffset PlacedAt => Orders.Max(order => order.PlacedAt);

    /// <summary>How far they have got, such as "2 sent, 1 partly sent".</summary>
    public string StatesText => string.Join(", ", Orders.GroupBy(order => order.StateName)
        .Select(state => $"{state.Count()} {char.ToLowerInvariant(state.Key[0])}{state.Key[1..]}"));
}

/// <param name="Next">The order to continue after, or null on the last page.</param>
public sealed record OrderHistory(HistoryEntry[] Entries, int? Next);

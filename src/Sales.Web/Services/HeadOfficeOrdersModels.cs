namespace Sales.Web.Services;

public sealed record HeadOfficeOrderDto(
    int Id, string Customer, string Location, string Town, string RepName, DateTimeOffset SubmittedAt,
    string Despatched)
{
    /// <summary>Whether the Location is a prospect's, which accepting the Order makes a customer's.</summary>
    public bool IsProspect { get; init; }
    public string? LargeAnnotation { get; init; }

    public int Revision { get; init; }
    public DateTimeOffset? HeldAt { get; init; }
    public string? HoldNote { get; init; }
    public DateTimeOffset? RejectedAt { get; init; }
    public string? RejectionReason { get; init; }
}

/// <summary>The Held Orders queue (H-06), ordered oldest hold first.</summary>
public sealed record HeldOrderQueueDto(int Count, HeadOfficeOrderDto[] Items);

public sealed record ReleasedOrderDto(string State);

public sealed record DecidedOrderDto(int Id);

/// <summary>What a rep wrote down about a Location before it was a customer's, besides its address.</summary>
/// <param name="CustomerSince">The day on which it became a customer, or null while it is a prospect.</param>
/// <param name="IsFirstOrder">Whether accepting this order made it one.</param>
public sealed record OrderProspectDto(
    string? MainContact, string? LocationType, DateOnly? CustomerSince, bool IsFirstOrder);

public sealed record HeadOfficeOrderListDto(HeadOfficeOrderDto[] Items, int? Next);

/// <summary>The first and last day that a despatch recorded now can be for.</summary>
public sealed record DespatchWindowDto(DateOnly First, DateOnly Last);

public sealed record DespatchEntryDto(Guid ProductId, decimal Quantity);

/// <param name="Despatched">How much of the order was sent now, as in <see cref="DespatchProgressNames" />.</param>
public sealed record RecordedDespatchDto(string Despatched);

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

/// <summary>A product on the order that Head Office currently watches.</summary>
public sealed record WatchedOrderProductDto(Guid ProductId, string Sku, string Name, string? Note)
{
    public string Annotation => Note is null
        ? $"Watched product: {Name}"
        : $"Watched product: {Name} — {Note}";
}

/// <summary>A product on a pending order that is currently unavailable and will be removed at the cut-off.</summary>
public sealed record UnavailableOrderProductDto(Guid ProductId, string Sku, string Name, string Reason)
{
    public string Annotation => Reason == "Retired"
        ? $"Unavailable line: {Name} is retired and will be removed at the order cut-off"
        : $"Unavailable line: {Name} is no longer in an active Range and will be removed at the order cut-off";
}

/// <summary>A run-out product on an order whose total ordered quantity exceeds what Head Office set for run-out.</summary>
public sealed record OversoldOrderProductDto(
    Guid ProductId, string Sku, string Name, decimal OversoldBy, string Unit)
{
    public string Annotation =>
        $"Oversold: {Name} is oversold by {Units.Describe(OversoldBy, Unit)} across Run-out Orders";
}

/// <summary>A product on an order whose demand exceeds available stock.</summary>
public sealed record StockShortfallProductDto(
    Guid ProductId, string Sku, string Name, decimal ShortBy, decimal Demand, decimal OnHand, string Unit, bool IsRouted)
{
    public string AnnotationFor(string orderState) => IsRouted
        ? $"Stock shortfall: {Name} is short by {Units.Describe(ShortBy, Unit)} ({Units.Describe(Demand, Unit)} outstanding, {Units.Describe(OnHand, Unit)} on hand) — routed to Stock Allocation"
        : orderState == "Held"
            ? $"Stock shortfall: {Name} is short by {Units.Describe(ShortBy, Unit)} ({Units.Describe(Demand, Unit)} needed across open Orders, {Units.Describe(OnHand, Unit)} on hand) — will route to Stock Allocation if released"
            : $"Stock shortfall: {Name} is short by {Units.Describe(ShortBy, Unit)} ({Units.Describe(Demand, Unit)} needed across open Orders, {Units.Describe(OnHand, Unit)} on hand) — will route to Stock Allocation at cut-off";
}

/// <summary>Unshipped quantity of a product released to the warehouse via Stock Allocation.</summary>
public sealed record ReleasedOrderProductDto(
    Guid ProductId, string Sku, string Name, decimal ReleasedQuantity, string Unit);

/// <param name="Revision">Goes up with every change. A despatch says which one it is for.</param>
/// <param name="State">Pending, Accepted or Cancelled.</param>
/// <param name="Despatched">How much was sent, as in <see cref="DespatchProgressNames" />.</param>
/// <param name="OrderedBy">The Master Location that ordered it for this branch, or null when the location did.</param>
/// <param name="CutOffAt">When a pending order is accepted. Null for any other.</param>
/// <param name="DespatchWindow">Null when there is nothing to despatch.</param>
/// <param name="Lines">Head Office sees every product, so each line has one.</param>
public sealed record HeadOfficeOrderDetailsDto(
    int Id,
    int Revision,
    CustomerDto Customer,
    LocationDto Location,
    string State,
    string Despatched,
    string RepName,
    string? OrderedBy,
    DateTimeOffset TakenAt,
    DateTimeOffset SubmittedAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? CutOffAt,
    DespatchWindowDto? DespatchWindow,
    SavedOrderLineDto[] Lines,
    NotSuppliedLineDto[] NotSupplied,
    OrderOfferDto[] Offers)
{
    /// <summary>The Location's street address now, or null when none is saved.</summary>
    public string? Address { get; init; }

    /// <summary>Null for a Location that never was a prospect's.</summary>
    public OrderProspectDto? Prospect { get; init; }

    /// <summary>Whether the rep flagged this order for Head Office attention.</summary>
    public bool IsFlagged { get; init; }
    public string? LargeAnnotation { get; init; }

    /// <summary>Optional note written by the rep when flagging this order for Head Office.</summary>
    public string? FlagNote { get; init; }

    /// <summary>Whether this non-prospect location has no prior accepted orders.</summary>
    public bool IsNewLocation { get; init; }

    /// <summary>Products on this order that Head Office currently watches, deduplicated by product.</summary>
    public WatchedOrderProductDto[] WatchedProducts { get; init; } = [];

    /// <summary>Products on a pending order that are unavailable and will be removed at cut-off.</summary>
    public UnavailableOrderProductDto[] UnavailableLines { get; init; } = [];

    /// <summary>Run-out products on this order whose total ordered quantity exceeds the run-out quantity.</summary>
    public OversoldOrderProductDto[] OversoldProducts { get; init; } = [];

    /// <summary>Products on this order whose demand exceeds available stock.</summary>
    public StockShortfallProductDto[] StockShortfalls { get; init; } = [];

    /// <summary>Unshipped quantities released to the warehouse via Stock Allocation.</summary>
    public ReleasedOrderProductDto[] WarehouseReleases { get; init; } = [];

    public DateTimeOffset? HeldAt { get; init; }
    public string? HoldNote { get; init; }
    public DateTimeOffset? RejectedAt { get; init; }
    public string? RejectionReason { get; init; }

    /// <summary>Plain-sentence operational annotations shown read-only on Head Office Order Detail (H-02).</summary>
    public string[] Annotations
    {
        get
        {
            List<string> notes = [];
            if (IsProspect && State is "Pending" or "Held")
                notes.Add(ProspectOrders.Annotation);
            else if (Prospect is { IsFirstOrder: true })
                notes.Add("First Order: accepting it made this Prospect a customer.");

            if (LargeAnnotation is not null)
                notes.Add(LargeAnnotation);

            if (IsFlagged)
                notes.Add(FlagNote is null
                    ? $"Flagged by {RepName} for Head Office attention"
                    : $"Flagged by {RepName}: {FlagNote}");

            foreach (WatchedOrderProductDto watched in WatchedProducts)
                notes.Add(watched.Annotation);

            if (IsNewLocation)
                notes.Add("New Location: no prior Accepted Orders for this Location");

            foreach (UnavailableOrderProductDto unavailable in UnavailableLines)
                notes.Add(unavailable.Annotation);

            foreach (NotSuppliedLineDto removed in NotSupplied)
            {
                string name = removed.Product?.Name ?? "Unavailable product";
                string why = removed.Reason switch
                {
                    "Retired" => "retired",
                    "OnlyRewardLeft" => "nothing else on the Order could be supplied",
                    _ => "no longer in an active Range"
                };
                notes.Add($"Unavailable line removed at cut-off: {name} ({why})");
            }

            foreach (OversoldOrderProductDto oversold in OversoldProducts)
                notes.Add(oversold.Annotation);

            foreach (StockShortfallProductDto shortfall in StockShortfalls)
                notes.Add(shortfall.AnnotationFor(State));

            return [.. notes];
        }
    }

    public bool IsProspect => Prospect is { CustomerSince: null };

    public decimal Total => Lines.Sum(line => line.Total) - Offers.Sum(offer => offer.Discount);

    public string StateName => DespatchProgressNames.DescribeState(State, Despatched);

    /// <summary>What the order's state means for Head Office.</summary>
    public string? StateText => (State, NotSupplied.Length) switch
    {
        ("Cancelled", 0) => "Cancelled by the rep before the order cut-off. Nothing will be supplied.",
        ("Cancelled", _) =>
            "Cancelled at the order cut-off, because every product on it was Unavailable by then. Nothing will be supplied.",
        _ => DescribeState(State)
    };

    /// <summary>What a state means for every order that is in it.</summary>
    internal static string? DescribeState(string state) => state switch
    {
        "Accepted" => "Accepted at the order cut-off and released to the warehouse.",
        "Pending" => "Accepted automatically at the order cut-off. Until then, the rep can still change or cancel it.",
        "Held" => "On hold — will not accept at the order cut-off until Head Office releases it.",
        "Rejected" => "Rejected by Head Office. Nothing will be supplied.",
        "Cancelled" => "Cancelled by the rep before the order cut-off, or at the cut-off because every product on it was " +
            "Unavailable by then. Nothing will be supplied.",
        _ => null
    };
}

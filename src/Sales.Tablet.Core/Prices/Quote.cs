using System.Text.Json.Serialization;

namespace Sales.Tablet.Core.Prices;

/// <summary>A product as the rep types it on a quote or an Order. An Order that is in progress is saved with these.</summary>
public sealed class QuotedLine
{
    public required Guid ProductId { get; init; }
    public required string Name { get; init; }
    public required string Sku { get; init; }
    public required string Unit { get; set; }
    public bool IsFree { get; init; }

    /// <summary>What is in the quantity box.</summary>
    public string? Quantity { get; set; }

    /// <summary>The lower price that the rep gives, or null.</summary>
    public decimal? LowerPrice { get; set; }

    /// <summary>Why they give it. A quote has none.</summary>
    public string? Reason { get; set; }

    /// <summary>
    ///     How much of it was on the Order while it could still be ordered, or null when it never was. That much can stay
    ///     when the product becomes Unavailable.
    /// </summary>
    public decimal? Kept { get; set; }

    [JsonIgnore] public decimal? Amount => Units.Read(Quantity);

    /// <summary>How much of it is there, such as "2" or "0.5 kg".</summary>
    [JsonIgnore] internal string AmountText => Units.Describe(Amount ?? 0m, Unit);

    internal static QuotedLine Of(RepProductDto product, bool isFree, decimal quantity) => new()
    {
        ProductId = product.Id,
        Name = product.Name,
        Sku = product.Sku,
        Unit = product.Measure.Unit,
        IsFree = isFree,
        Quantity = Units.Format(quantity)
    };

    /// <summary>Says why the quantity can't be used now, or returns null when it can.</summary>
    /// <param name="current">The product as it is sold now. A Sync can change that.</param>
    /// <param name="most">The most that the rep can give free, or null for what the customer buys.</param>
    internal string? FindProblem(RepProductDto? current, decimal? most)
    {
        if (current is null)
            return "No longer available to you. Remove it.";
        if (!current.IsOrderable && Kept is null)
            return $"Can't be ordered: {current.UnavailableReason}.";
        if (IsFree && !current.IsDiscontinuing)
            return "Only a product that is being discontinued can be given free of charge. Remove it.";
        if (current.Measure.FindProblem(Amount) is { } problem)
            return problem;
        if (!current.IsOrderable && Amount > Kept)
            return $"Enter {Units.Describe(Kept!.Value, Unit)} or less. You can't order more of it now.";
        return Amount > most
            ? $"Enter {Units.Describe(most.Value, Unit)} or less. That is what you have left to give this month."
            : null;
    }

    /// <summary>Takes the unit that the product is sold by now. A lower price for another unit says nothing about this one.</summary>
    internal void Follow(RepProductDto current)
    {
        if (current.Measure.Unit != Unit)
            (Unit, LowerPrice, Reason, Kept) = (current.Measure.Unit, null, null, null);
    }

    internal EnteredLine Read() => new(ProductId, Amount!.Value, Unit)
    {
        IsFree = IsFree,
        Override = LowerPrice is { } price ? new PriceOverrideDto(price, Reason ?? string.Empty) : null
    };
}

/// <summary>
///     Products and quantities that a rep enters for a location, with what they cost. They try them out to tell the
///     customer, or build an Order with them.
/// </summary>
/// <param name="lines">Those of an Order, which follow each change. Null for a quote, which is not kept.</param>
public sealed class Quote(List<QuotedLine>? lines = null)
{
    private readonly List<QuotedLine> _lines = lines ?? [];

    public IReadOnlyList<QuotedLine> Lines => _lines;

    /// <summary>Whether it is what an Order has, and not only a quote.</summary>
    public bool IsOrder { get; } = lines is not null;

    /// <summary>Whether this can be an Order: it has products, and nothing about them has to change.</summary>
    public bool IsComplete => _lines.Count > 0 && Problems.Count == 0 && !Order.IsBlocked;

    /// <summary>What the lines without a problem cost.</summary>
    public PricedOrder Order { get; private set; } = new([], [], [], 0m);

    /// <summary>What is wrong with a line, for those that do not count.</summary>
    public IReadOnlyDictionary<QuotedLine, string> Problems { get; private set; } = new Dictionary<QuotedLine, string>();

    /// <summary>What to say about the offers that the latest change took away.</summary>
    public string[] Lost { get; private set; } = [];

    public bool IsFull => _lines.Count >= CallLimits.MaxOrderLines;

    public QuotedLine? Find(Guid productId, bool isFree = false) =>
        _lines.Find(line => line.ProductId == productId && line.IsFree == isFree);

    /// <summary>
    ///     Adds a product, with the least that can be ordered or a quantity that is given. More of one that is there
    ///     already is added to it.
    /// </summary>
    public QuotedLine? Add(RepProductDto product, decimal? quantity = null, bool isFree = false)
    {
        if (Find(product.Id, isFree) is { } line)
        {
            // What is in the box can be no number, and then the quantity that is asked for takes its place.
            decimal total = (line.Amount ?? 0m) + (quantity ?? 0m);
            if (quantity is not null)
                line.Quantity = Units.Format(total);
            return line;
        }

        if (IsFull)
            return null;
        _lines.Add(line = QuotedLine.Of(product, isFree, quantity ?? product.Measure.Minimum));
        return line;
    }

    public void Remove(QuotedLine line) => _lines.Remove(line);

    /// <summary>Works everything out again after a change.</summary>
    /// <param name="isSame">Whether it is only the same quote at other prices, which takes no offer away from the rep.</param>
    public void Price(LocationPrices prices, bool isSame = false)
    {
        Dictionary<QuotedLine, string> problems = [];
        decimal left = prices.FreeRemaining;
        foreach (QuotedLine line in _lines)
        {
            RepProductDto? current = prices.Find(line.ProductId);
            if (current is not null)
                line.Follow(current);
            if (line.FindProblem(current, line.IsFree ? Math.Max(0m, left) : null) is { } problem)
                problems.Add(line, problem);
            else
            {
                if (line.IsFree)
                    left -= line.Amount!.Value;
                if (IsOrder && current!.IsOrderable)
                    line.Kept = line.Amount;
            }
        }

        PricedOrder before = Order;
        Problems = problems;
        Order = prices.Price([.. _lines.Where(line => !problems.ContainsKey(line)).Select(line => line.Read())]);
        Lost = isSame ? [] : Order.DescribeLost(before);
    }
}

namespace Sales.Tablet.Core.Prices;

/// <summary>A product as the rep types it on a quote.</summary>
public sealed class QuotedLine(RepProductDto product, bool isFree, string quantity)
{
    public Guid ProductId => product.Id;
    public string Name => product.Name;
    public string Sku => product.Sku;
    public string Unit { get; private set; } = product.Measure.Unit;
    public bool IsFree => isFree;

    /// <summary>What is in the quantity box.</summary>
    public string? Quantity { get; set; } = quantity;

    /// <summary>The lower price that the rep gives, or null.</summary>
    public decimal? LowerPrice { get; set; }

    /// <summary>Says why the quantity can't be used now, or returns null when it can.</summary>
    /// <param name="current">The product as it is sold now. A Sync can change that.</param>
    /// <param name="most">The most that the rep can give free, or null for what the customer buys.</param>
    internal string? FindProblem(RepProductDto? current, decimal? most)
    {
        if (current is null)
            return "No longer available to you. Remove it.";

        decimal? entered = Units.Read(Quantity);
        return !current.IsOrderable ? $"Can't be ordered: {current.UnavailableReason}."
            : isFree && !current.IsDiscontinuing
            ? "Only a product that is being discontinued can be given free of charge. Remove it."
            : current.Measure.FindProblem(entered) ??
              (entered > most ? $"Enter {Units.Describe(most.Value, Unit)} or less. That is what you have left to give this month." : null);
    }

    /// <summary>Takes the unit that the product is sold by now. A lower price for another unit says nothing about this one.</summary>
    internal void Follow(RepProductDto current)
    {
        if (current.Measure.Unit != Unit)
            (Unit, LowerPrice) = (current.Measure.Unit, null);
    }

    internal EnteredLine Read() => new(ProductId, Units.Read(Quantity)!.Value, Unit)
    {
        IsFree = isFree, Override = LowerPrice is { } price ? new PriceOverrideDto(price, string.Empty) : null
    };
}

/// <summary>
///     Products and quantities that a rep tries out for a location, to tell the customer what they would cost. It is no
///     Order, and it is not kept.
/// </summary>
public sealed class Quote
{
    private readonly List<QuotedLine> _lines = [];

    public IReadOnlyList<QuotedLine> Lines => _lines;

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
            decimal total = (Units.Read(line.Quantity) ?? 0m) + (quantity ?? 0m);
            if (quantity is not null)
                line.Quantity = Units.Format(total);
            return line;
        }

        if (IsFull)
            return null;
        _lines.Add(line = new QuotedLine(product, isFree, Units.Format(quantity ?? product.Measure.Minimum)));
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
            else if (line.IsFree)
                left -= Units.Read(line.Quantity)!.Value;
        }

        PricedOrder before = Order;
        Problems = problems;
        Order = prices.Price([.. _lines.Where(line => !problems.ContainsKey(line)).Select(line => line.Read())]);
        Lost = isSame ? [] : Order.DescribeLost(before);
    }
}

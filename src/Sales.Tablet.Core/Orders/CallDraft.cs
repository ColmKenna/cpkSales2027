using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Prices;

namespace Sales.Tablet.Core.Orders;

/// <summary>
///     The Order that a rep builds while they record a Call. It is on the tablet from its first product on. The rep finishes
///     it on its own page, and it is sent after the Call.
/// </summary>
internal sealed class CallDraft(TabletDay day, CapturedCall call)
{
    private CapturedOrder? _order;

    /// <summary>Its products. There are none before the rep adds one.</summary>
    public Quote Quote { get; private set; } = new([]);

    /// <summary>What products cost at the place of the Call now, or null when the snapshot does not have that.</summary>
    public LocationPrices? Prices { get; private set; }

    /// <summary>Reads the Order again after something else changed it, and prices it anew after a Sync or at midnight.</summary>
    public void Refresh()
    {
        CapturedOrder? order = day.Orders.FindDraft(call.Id);
        LocationPrices? prices = day.PricesAt(day.FindLocation(call), order);
        if (order == _order && prices == Prices)
            return;

        if (order != _order)
            (_order, Quote) = (order, new Quote(order?.Lines ?? []));
        Prices = prices;
        if (order is not null)
            day.Price(order, Quote, isSame: true);
    }

    /// <summary>Makes a quantity the one that is on the Order. Returns whether there is room for the product.</summary>
    /// <param name="insteadOf">The product that it replaces, or null.</param>
    public Task<bool> SetAsync(RepProductDto product, decimal quantity, Guid? insteadOf) => ChangeAsync(order =>
    {
        if (Quote.Find(product.Id) is { } line)
            line.Quantity = Units.Format(quantity);
        else if (Quote.Add(product, quantity) is null)
            return false;
        if (insteadOf is { } replaced)
            order.Replace(replaced, product.Id);
        return true;
    });

    /// <summary>Adds to what is on the Order of a product. Returns whether there is room for it.</summary>
    public Task<bool> AddAsync(RepProductDto product, decimal quantity) =>
        ChangeAsync(_ => Quote.Add(product, quantity) is not null);

    /// <summary>Takes a line off the Order. Without any, there is no Order.</summary>
    public async Task RemoveAsync(QuotedLine line)
    {
        if (Quote.Lines.Count > 1)
            await ChangeAsync(_ =>
            {
                Quote.Remove(line);
                return true;
            });
        else
            await day.Orders.DiscardAsync(_order!);
    }

    /// <summary>Names what is on the Order instead of a product, such as "Gauze Roll, 2 m", or returns null.</summary>
    public string? DescribeReplacements(Guid productId) =>
        (_order?.Replaced ?? []).Where(link => link.ProductId == productId)
            .Select(link => Quote.Find(link.ReplacementId))
            .OfType<QuotedLine>()
            .Select(line => $"{line.Name}, {line.AmountText}")
            .ToArray() is { Length: > 0 } replacements
            ? string.Join("; ", replacements)
            : null;

    private async Task<bool> ChangeAsync(Func<CapturedOrder, bool> change)
    {
        if (_order is null)
        {
            _order = day.Orders.Start(day.Snapshot!, day.FindLocation(call)!, call);
            Quote = new Quote(_order.Lines);
        }

        CapturedOrder order = _order;
        if (!change(order))
            return false;

        day.Price(order, Quote);
        await day.Orders.KeepAsync(order);
        return true;
    }
}

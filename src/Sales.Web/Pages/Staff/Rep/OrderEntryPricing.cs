using System.Globalization;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

internal static class OrderEntryPricing
{
    public static DraftOrderLineDto? FindLine(DraftOrderDto order, Guid productId) =>
        Array.Find(order.Lines, line => line.ProductId == productId && line is { IsFree: false, IsReward: false });

    public static DraftOrderLineDto? FindFreeLine(DraftOrderDto order, Guid productId) =>
        Array.Find(order.Lines, line => line.ProductId == productId && line.IsFree);

    public static string? DescribeQuantity(DraftOrderDto order, Guid productId)
    {
        string? free = FindFreeLine(order, productId) is { } line ? $"{line.QuantityText} free" : null;
        return FindLine(order, productId)?.QuantityText is { } paid ? free is null ? paid : $"{paid} and {free}" : free;
    }

    public static bool CanGiveFree(DraftOrderDto order, RepProductDto product) =>
        FindFreeLine(order, product.Id) is not null ||
        (product.IsDiscontinuing && order.FreeRemaining >= product.Measure.Minimum);

    public static LinePrice PriceDraftLine(DraftOrderDto order, RepProductDto product) =>
        !order.IsPending && FindLine(order, product.Id) is { } line && line.Unit == product.Measure.Unit
            ? new LinePrice(ApplyOverride(product, line), line.Quantity)
            {
                Offers = LineOfferNote.ListFor(line, order.Offers)
            }
            : new LinePrice(product);

    public static LinePrice PriceOnOrder(DraftOrderDto order, RepProductDto product) =>
        FindLine(order, product.Id) switch
        {
            { Total: { } total } line when order.IsPending =>
                new LinePrice(product, line.Quantity, total)
                {
                    FixedText = DescribeFixedPrice(line), Offers = LineOfferNote.ListFor(line, order.Offers)
                },
            { Total: { } total } line => new LinePrice(product, line.Quantity, total, line.ActiveOverride?.Price)
            {
                Offers = LineOfferNote.ListFor(line, order.Offers)
            },
            _ => new LinePrice(product)
        };

    public static string DescribeFixedPrice(DraftOrderLineDto line)
    {
        string source = line is { Override: not null, ResolvedPrice: { } before }
            ? $"your Price Override, instead of {before:C}"
            : OrderEntryModel.FixedPriceKind;
        return $"{line.QuantityText} at {Units.RateText(line.UnitPrice!.Value, line.Unit)} ({source})";
    }

    public static RepProductDto ApplyOverride(RepProductDto product, DraftOrderLineDto line) =>
        line.ActiveOverride is { } lower && line.Unit == product.Measure.Unit
            ? product.WithOverride(lower.Price)
            : product;

    public static string? DescribeReplacements(DraftOrderDto order, LowProductDto low) =>
        low.ReplacementIds.Select(id => FindLine(order, id)).OfType<DraftOrderLineDto>()
            .Where(line => line.Product is not null)
            .Select(line => $"{line.Product!.Name}, {line.QuantityText}")
            .ToArray() is { Length: > 0 } replacements
            ? string.Join("; ", replacements)
            : null;

    public static decimal? ReadSeenPrice(
        List<OrderEntryModel.SeenBreak> seenBreaks, string? seenPrice, decimal quantity) =>
        ReadPrice(seenBreaks.FindLast(step => Units.Read(step.FromQuantity) <= quantity)?.Price ?? seenPrice);

    public static decimal? ReadPrice(string? text) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal price)
            ? price
            : null;
}

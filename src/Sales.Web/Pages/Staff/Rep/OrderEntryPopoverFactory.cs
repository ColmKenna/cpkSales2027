using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

internal static class OrderEntryPopoverFactory
{
    // The order comes first, because a line on a pending order keeps how it is sold.
    public static RepProductDto? FindShown(DraftOrderDto order, RepProductMatchesDto? found, Guid id) =>
        OrderEntryPricing.FindLine(order, id)?.Product ??
        Array.Find(order.Low?.Items ?? [], item => item.Product.Id == id)?.Product ??
        Array.Find(
            [.. (found?.Agreed ?? []).SelectMany(range => range.Items), .. found?.Items ?? []],
            item => item.Id == id);

    public static QuantityPopover? CreateQuantityPopover(
        DraftOrderDto order,
        RepProductMatchesDto? found,
        Guid productId,
        Guid? replaces,
        bool isPost,
        string? postedQuantity)
    {
        LowProductDto? low = Array.Find(order.Low?.Items ?? [], item => item.Product.Id == productId);
        DraftOrderLineDto? line = OrderEntryPricing.FindLine(order, productId);
        RepProductDto? original = replaces is { } originalId ? FindShown(order, found, originalId) : null;
        RepProductDto? product = FindShown(order, found, productId) ?? original?.FindReplacement(productId);

        // A product that is not on this tab has no popover, for example after its permission was removed. Neither
        // has one that can no longer be ordered, unless it is on the order already.
        if (product is null || (line is null && !product.IsOrderable))
            return null;

        RepProductDto priced = line is null ? product
            : !order.IsPending ? OrderEntryPricing.ApplyOverride(product, line)
            : line.UnitPrice is { } price ? product with { UnitPrice = price }
            : product;
        string? quantity = isPost
            ? postedQuantity
            : line is null || line.Unit != product.Measure.Unit ? null : Units.Format(line.Quantity);
        return new QuantityPopover(
            priced,
            low?.StockText,
            quantity,
            original,
            !order.IsPending && priced.UnitPrice < product.UnitPrice ? priced.UnitPrice : null,
            order.IsPending && line is not null)
        {
            IsInOffer = line is { IsInOffer: true }
        };
    }

    public static FreePopover? CreateFreePopover(
        DraftOrderDto order,
        RepProductMatchesDto? found,
        Guid freeFor,
        bool isPost,
        string? postedQuantity)
    {
        DraftOrderLineDto? line = OrderEntryPricing.FindFreeLine(order, freeFor);
        if ((line?.Product ?? FindShown(order, found, freeFor)) is not { } given ||
            !OrderEntryPricing.CanGiveFree(order, given))
            return null;

        string? quantity = isPost
            ? postedQuantity
            : line is null || line.Unit != given.Measure.Unit ? null : Units.Format(line.Quantity);
        return new FreePopover(given, line?.MostFree ?? order.FreeRemaining, quantity, line is not null);
    }
}

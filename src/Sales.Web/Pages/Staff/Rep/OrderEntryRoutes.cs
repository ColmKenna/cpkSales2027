using System.Globalization;
using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

internal readonly record struct OrderEntryRouteState(
    int LocationId,
    int? OrderId,
    string Tab,
    string? Search,
    int? CategoryId,
    int? RangeId,
    int? BrandId);

internal static class OrderEntryRoutes
{
    public static Dictionary<string, string> AtTab(int locationId, int? orderId, string tab)
    {
        var values = new Dictionary<string, string>
        {
            ["locationId"] = locationId.ToString(CultureInfo.InvariantCulture), ["tab"] = tab
        };
        if (orderId is { } id)
            values["orderId"] = id.ToString(CultureInfo.InvariantCulture);
        return values;
    }

    public static Dictionary<string, string> HereAt(
        OrderEntryRouteState state, string? cursor, Guid? productId = null, Guid? replaces = null)
    {
        Dictionary<string, string> values = AtTab(state.LocationId, state.OrderId, state.Tab);
        if (!string.IsNullOrWhiteSpace(state.Search))
            values["search"] = state.Search;
        if (state.CategoryId is { } categoryId)
            values["categoryId"] = categoryId.ToString(CultureInfo.InvariantCulture);
        if (state.RangeId is { } rangeId)
            values["rangeId"] = rangeId.ToString(CultureInfo.InvariantCulture);
        if (state.BrandId is { } brandId)
            values["brandId"] = brandId.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(cursor))
            values["cursor"] = cursor;
        if (productId is { } id)
            values["productId"] = id.ToString();
        if (replaces is { } originalId)
            values["replaces"] = originalId.ToString();
        return values;
    }

    public static Dictionary<string, string> AtMissing(
        OrderEntryRouteState state, string? cursor, MissingProductDto missing)
    {
        NamedProductDto product = missing.Product!;
        if (missing.IsOnOrder)
            return HereAt(state, cursor, product.Id);

        Dictionary<string, string> values = AtTab(state.LocationId, state.OrderId, OrderEntryModel.PadTab);
        values["search"] = product.Sku;
        values["productId"] = product.Id.ToString();
        return values;
    }
}

using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.Catalog;

/// <param name="Locations">How many locations had some of the product when it was last counted there.</param>
/// <param name="RecentOrders">How many orders with the product were accepted lately.</param>
/// <param name="OpenOrders">How many draft and pending orders have the product.</param>
internal sealed record UnavailableProduct(
    Guid Id, string Sku, string Name, int Locations, int RecentOrders, int OpenOrders)
{
    /// <summary>The products that replace it, whatever state those are in.</summary>
    public IReadOnlyList<LinkedProduct> ReplacedBy { get; init; } = [];
}

/// <summary>Reads who would notice that products go off sale.</summary>
internal static class ProductImpactQueries
{
    public const int RecentDays = 30;
    public const int MaxProducts = 500;

    /// <summary>The orders that are not accepted yet: drafts, pending and held ones.</summary>
    public static IQueryable<LocationOrder> OpenOrders(this OrderingDbContext db) =>
        db.LocationOrders.Where(order =>
            order.State == LocationOrderState.Draft ||
            order.State == LocationOrderState.Pending ||
            order.State == LocationOrderState.Held);

    /// <summary>Lists the products, starting with those that the most locations stock. A very long list is cut.</summary>
    public static async Task<IReadOnlyList<UnavailableProduct>> ReadProductImpactAsync(
        this OrderingDbContext db,
        IQueryable<CatalogItem> products,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Stock that was mentioned on the phone is not a stock check, unless it adds to one or a visit adds to it.
        var counts =
            from call in db.Calls
            from line in call.StockLines
            where line.Count != null &&
                (call.Channel == CallChannel.InPerson || call.FollowUpOf!.Channel == CallChannel.InPerson)
            select new { call.Id, call.LocationId, call.CapturedAtUtc, line.ProductId, line.Count };

        // A later visit that did not count the product says nothing about it, so the count before that stands.
        var stocked = counts.Where(count => count.Count > 0 && !counts.Any(later =>
            later.ProductId == count.ProductId && later.LocationId == count.LocationId &&
            (later.CapturedAtUtc > count.CapturedAtUtc ||
             (later.CapturedAtUtc == count.CapturedAtUtc && later.Id > count.Id))));

        IQueryable<LocationOrder> open = db.OpenOrders();
        DateTimeOffset since = now.AddDays(-RecentDays);
        List<UnavailableProduct> impact = await products
            .Select(item => new
            {
                item.Id,
                item.Sku,
                item.Name,
                Locations = stocked.Count(count => count.ProductId == item.Id),
                RecentOrders = db.LocationOrders.Count(order =>
                    order.State == LocationOrderState.Accepted && order.AcceptedAtUtc >= since &&
                    order.Lines.Any(line => line.ProductId == item.Id)),
                OpenOrders = open.Count(order => order.Lines.Any(line => line.ProductId == item.Id))
            })
            .OrderByDescending(item => item.Locations)
            .ThenByDescending(item => item.RecentOrders)
            .ThenBy(item => item.Sku)
            .Take(MaxProducts)
            .Select(item => new UnavailableProduct(
                item.Id, item.Sku, item.Name, item.Locations, item.RecentOrders, item.OpenOrders))
            .ToListAsync(cancellationToken);

        ILookup<Guid, LinkedProduct> replacements = await db.ReadReplacementsAsync(
            [.. impact.Select(item => item.Id)], db.CatalogItems, cancellationToken);
        return
        [
            .. impact.Select(item =>
                replacements.Contains(item.Id) ? item with { ReplacedBy = [.. replacements[item.Id]] } : item)
        ];
    }
}

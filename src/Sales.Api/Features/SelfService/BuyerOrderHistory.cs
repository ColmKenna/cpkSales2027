using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.SelfService;

/// <summary>An order in a buyer's history, as it is now. The times are in Irish time.</summary>
/// <param name="CutOffAt">When it is processed. Null once its cut-off has passed, and when it is on hold.</param>
/// <param name="IsOwn">Whether the buyer placed it themselves.</param>
/// <param name="Colleague">The other buyer who placed it. Null for the buyer's own order and for one that a rep took.</param>
internal sealed record HistoryOrder(
    int Id,
    int LocationId,
    string Location,
    string Town,
    LocationOrderState State,
    DespatchProgress Despatched,
    DateTimeOffset PlacedAt,
    DateTimeOffset? CutOffAt,
    bool IsOwn,
    string? Colleague)
{
    /// <summary>How many products are on it. Zero unless some of it was sent and some was not.</summary>
    public int Products { get; init; }

    /// <summary>How many of <see cref="Products" /> were not sent in full yet.</summary>
    public int Outstanding { get; init; }
}

/// <summary>One order, or those for several branches that were made together.</summary>
/// <param name="TogetherId">What orders that were made together share. Null for one order.</param>
internal sealed record HistoryEntry(int? TogetherId, IReadOnlyList<HistoryOrder> Orders);

/// <param name="Next">The order to continue after, or null on the last page.</param>
internal sealed record OrderHistory(IReadOnlyList<HistoryEntry> Entries, int? Next);

/// <summary>
///     Lists every order for the locations that a buyer may order for: their own, those of colleagues, and those that a rep
///     took. Drafts are not in it.
/// </summary>
internal static class BuyerOrderHistory
{
    /// <summary>How many entries a page has. Orders that were made together count as one.</summary>
    internal const int PageSize = 20;

    public static void MapBuyerOrderHistory(this RouteGroupBuilder customer) => customer.MapGet("/orders", ListAsync);

    /// <summary>The orders that a buyer may read. They may change only the ones that they placed.</summary>
    internal static IQueryable<LocationOrder> Visible(OrderingDbContext db, CustomerAccess account)
    {
        IQueryable<Location> scope = BuyerLocations.Scope(db, account);
        return db.LocationOrders.AsNoTracking()
            .Where(o => o.State != LocationOrderState.Draft && scope.Any(l => l.Id == o.LocationId));
    }

    private static async Task<IResult> ListAsync(HttpContext http, OrderingDbContext db, OrderCutOff cutOff,
        TimeProvider clock, CancellationToken token, int? locationId = null, int? after = null)
    {
        if (await CustomerAuthentication.CurrentAsync(http, db, clock, token) is not { } account)
            return Results.Unauthorized();
        return await ReadAsync(db, account, cutOff, locationId, after, token) is { } history
            ? Results.Ok(history)
            : Results.NotFound();
    }

    /// <summary>
    ///     Reads a page, last placed first. Returns null when the location is not one of the buyer's, or when they can't
    ///     read the order to continue after.
    /// </summary>
    /// <param name="locationId">Lists only the orders for this location, each by itself.</param>
    internal static async Task<OrderHistory?> ReadAsync(OrderingDbContext db, CustomerAccess account, OrderCutOff cutOff,
        int? locationId, int? after, CancellationToken token = default)
    {
        if (locationId is not null && !await BuyerLocations.Scope(db, account).AnyAsync(l => l.Id == locationId, token))
            return null;

        IQueryable<LocationOrder> visible = Visible(db, account);
        IQueryable<LocationOrder> firsts = locationId is null
            ? LastOfEach(visible)
            : visible.Where(o => o.LocationId == locationId);
        if (after is not null)
        {
            DateTimeOffset? last = await visible.Where(o => o.Id == after).Select(o => o.SubmittedAtUtc)
                .SingleOrDefaultAsync(token);
            if (last is null)
                return null;
            firsts = firsts.Where(o => o.SubmittedAtUtc < last || (o.SubmittedAtUtc == last && o.Id < after));
        }

        var page = await firsts.OrderByDescending(o => o.SubmittedAtUtc).ThenByDescending(o => o.Id)
            .Take(PageSize + 1)
            .Select(o => new { o.Id, TogetherId = locationId == null ? o.SplitFromId : null })
            .ToListAsync(token);
        int? next = CursorPagination.TrimLookahead(page, PageSize) ? page[^1].Id : null;

        int[] ids = [.. page.Select(first => first.Id)];
        int?[] together = [.. page.Select(first => first.TogetherId).Where(id => id is not null)];
        var rows = await visible.Where(o => ids.Contains(o.Id) || together.Contains(o.SplitFromId))
            .OrderBy(o => o.Location.NormalizedName).ThenBy(o => o.Id)
            .Select(o => new
            {
                o.Id,
                o.LocationId,
                Location = o.Location.Name,
                Town = o.Location.Town.Name,
                o.State,
                o.Despatched,
                o.SubmittedAtUtc,
                o.CustomerContactId,
                Buyer = o.CustomerContact!.Name,
                o.SplitFromId
            })
            .ToListAsync(token);
        Dictionary<int, (int Products, int Outstanding)> parts = await CountPartsAsync(
            db, [.. rows.Where(row => row.Despatched == DespatchProgress.Part).Select(row => row.Id)], token);

        DateTimeOffset due = cutOff.LatestUtc;
        var orders = rows.ConvertAll(row =>
        {
            bool isOwn = row.CustomerContactId == account.ContactId;
            bool isWaiting = row.State == LocationOrderState.Pending && row.SubmittedAtUtc >= due;
            (int products, int outstanding) = parts.GetValueOrDefault(row.Id);
            return (row.SplitFromId, Order: new HistoryOrder(
                row.Id,
                row.LocationId,
                row.Location,
                row.Town,
                row.State,
                row.Despatched,
                BusinessCalendar.ToLocal(row.SubmittedAtUtc!.Value),
                isWaiting ? BusinessCalendar.ToLocal(cutOff.NextAfter(row.SubmittedAtUtc.Value)) : null,
                isOwn,
                isOwn ? null : row.Buyer) { Products = products, Outstanding = outstanding });
        });
        return new OrderHistory(
            page.ConvertAll(first =>
            {
                HistoryOrder[] own =
                [
                    .. orders.Where(o => first.TogetherId is null ? o.Order.Id == first.Id : o.SplitFromId == first.TogetherId)
                        .Select(o => o.Order)
                ];

                // Someone who may see only one of them need not know about the others.
                return new HistoryEntry(own.Length > 1 ? first.TogetherId : null, own);
            }),
            next);
    }

    /// <summary>
    ///     Leaves one of the orders that were made together: the last placed, which is where the list shows them. A rep
    ///     submits them one at a time.
    /// </summary>
    private static IQueryable<LocationOrder> LastOfEach(IQueryable<LocationOrder> visible) =>
        visible.Where(o => o.SplitFromId == null || !visible.Any(other =>
            other.OrderedById == o.OrderedById && other.SplitFromId == o.SplitFromId &&
            (other.SubmittedAtUtc > o.SubmittedAtUtc || (other.SubmittedAtUtc == o.SubmittedAtUtc && other.Id > o.Id))));

    private static async Task<Dictionary<int, (int Products, int Outstanding)>> CountPartsAsync(
        OrderingDbContext db, int[] orderIds, CancellationToken token)
    {
        if (orderIds.Length == 0)
            return [];
        var ordered = await db.LocationOrderLines.AsNoTracking().Where(line => orderIds.Contains(line.OrderId))
            .Select(line => new { line.OrderId, line.ProductId, line.Quantity }).ToListAsync(token);
        var sent = await db.Despatches.AsNoTracking().Where(despatch => orderIds.Contains(despatch.OrderId))
            .SelectMany(despatch => despatch.Lines, (despatch, line) => new { despatch.OrderId, line.ProductId, line.Quantity })
            .ToListAsync(token);
        ILookup<(int, Guid), decimal> quantities = sent.ToLookup(line => (line.OrderId, line.ProductId), line => line.Quantity);
        return ordered.GroupBy(line => (line.OrderId, line.ProductId))
            .Select(product => (product.Key.OrderId, IsOutstanding: product.Sum(line => line.Quantity) > quantities[product.Key].Sum()))
            .GroupBy(product => product.OrderId)
            .ToDictionary(order => order.Key, order => (order.Count(), order.Count(product => product.IsOutstanding)));
    }
}

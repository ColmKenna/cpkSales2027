using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Visits;

namespace Sales.Api.Features.SelfService;

internal sealed record BuyerProduct(Guid Id, string Sku, string Name, ProductMeasure Measure, decimal UnitPrice,
    ProductAvailability Availability, DateOnly? ExpectedBack, BuyerProduct[] Replacements)
{
    /// <summary>
    ///     The quantities that make it cheaper for the customer, without those that need more than is left. That is left
    ///     out rather than said, because how much stock there is stays with us.
    /// </summary>
    public IReadOnlyList<PriceStep> Breaks { get; init; } = [];

    internal static BuyerProduct From(RepProduct p) =>
        new(p.Id, p.Sku, p.Name, p.Measure, p.UnitPrice, p.Availability, p.ExpectedBack,
            [.. p.Replacements.Select(From)])
        {
            Breaks = [.. p.Breaks.Where(step => !(p.Measure.AtLeast(step.FromQuantity) > p.RunOutRemaining))]
        };
}

internal static class BuyerCatalogue
{
    internal static HashSet<Guid> Usual(IEnumerable<(int Order, Guid Product)> purchases) =>
        purchases.Distinct().GroupBy(p => p.Product).Where(g => g.Count() >= 2).Select(g => g.Key).ToHashSet();

    internal static async Task<IResult> ReadAsync(HttpContext http, int locationId, OrderingDbContext db,
        RepProductStore products, TimeProvider clock, CancellationToken token, string? search = null,
        int? categoryId = null, bool all = false, bool browse = false, int page = 1)
    {
        var account = await CustomerAuthentication.CurrentAsync(http, db, clock, token);
        if (account == null)
            return Results.Unauthorized();
        var scope = BuyerLocations.Scope(db, account);
        var place = await scope.SingleOrDefaultAsync(l => l.Id == locationId, token);
        if (place == null)
            return Results.NotFound();
        if (page is < 1 or > 100000 || search?.Length > 120)
            return Results.BadRequest();

        var usual = await ReadUsualAsync(db, account, scope, clock.GetUtcNow(), token);
        int parentId = place.MasterLocationId ?? locationId;
        var preferred = await db.AgreedRanges.Where(a => a.MasterLocationId == parentId && !a.Range.IsArchived)
            .SelectMany(a => a.Range.Products.Select(p => p.ProductId))
            .Where(id => products.Unrestricted.Any(i => i.Id == id)).Distinct().ToListAsync(token);
        var curated = preferred.Union(usual).ToArray();
        bool searching = !string.IsNullOrWhiteSpace(search);
        bool landing = !browse && !all && !searching && categoryId == null;
        var visible = products.Unrestricted.Matching(search);
        if (categoryId is { } id)
        {
            var tree = await CategoryStore.LoadHierarchyAsync(db, token);
            if (tree.Find(id) is not { } category)
                return Results.NotFound();
            int?[] ids = [.. tree.WithDescendants(category).Select(c => (int?)c.Id)];
            visible = visible.Where(i => ids.Contains(i.CategoryId));
        }
        if (landing)
            visible = visible.Where(i => usual.Contains(i.Id));
        else if (!all && !searching && curated.Length > 0)
            visible = visible.Where(i => curated.Contains(i.Id));

        const int size = 24;
        var keys = await visible.OrderByDescending(i => curated.Contains(i.Id))
            .ThenBy(i => i.Name).ThenBy(i => i.Sku).ThenBy(i => i.Id)
            .Skip((page - 1) * size).Take(size + 1).Select(i => i.Id).ToListAsync(token);
        var details = (await products.ReadAtAsync(locationId, null, keys.Take(size).ToArray(), token))
            .ToDictionary(i => i.Id);
        var items = keys.Take(size).Where(details.ContainsKey)
            .Select(id => new { product = BuyerProduct.From(details[id]), curated = curated.Length == 0 || curated.Contains(id) });
        var categories = await products.BuyerCategoriesAsync(token);
        return Results.Ok(new { items, categories, more = keys.Count > size, landing });
    }

    /// <summary>Finds what the buyer paid for on two or more orders of the last six months, for any of their locations.</summary>
    private static async Task<HashSet<Guid>> ReadUsualAsync(OrderingDbContext db, CustomerAccess account,
        IQueryable<Location> scope, DateTimeOffset now, CancellationToken token)
    {
        var since = BusinessCalendar.StartOf(BusinessCalendar.DayOf(now).AddMonths(-6));
        var purchases = await db.LocationOrders.AsNoTracking()
            .Where(o => o.CustomerContactId == account.ContactId && scope.Any(l => l.Id == o.LocationId) &&
                (o.State == LocationOrderState.Pending || o.State == LocationOrderState.Held || o.State == LocationOrderState.Accepted) &&
                o.CapturedAtUtc >= since && o.CapturedAtUtc <= now)
            .SelectMany(o => o.Lines.Where(l => !l.IsReward && !l.IsFree && l.Product.RestrictionGroupId == null)
                .Select(l => new { l.OrderId, l.ProductId })).ToListAsync(token);
        return Usual(purchases.Select(p => (p.OrderId, p.ProductId)));
    }
}

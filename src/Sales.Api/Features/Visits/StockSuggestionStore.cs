using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Coverage;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A product to count, with why it is suggested. LastCount and WasLow are what the last stock check said. A
///     product that was on it with neither was "Not checked".
/// </summary>
internal sealed record SuggestedProduct(
    Guid Id, string Sku, string Name, bool WasOnLastCheck, int? LastCount, bool WasLow, bool IsOnRecentOrder);

/// <summary>
///     The list that a stock check starts from, by product name. LastCheckedAt is in the reps' local time, or null
///     when the location has never had a stock check.
/// </summary>
internal sealed record SuggestedStock(DateTimeOffset? LastCheckedAt, IReadOnlyList<SuggestedProduct> Items);

/// <summary>Suggests what to count at a location, from what any rep last counted there and what it has ordered.</summary>
internal sealed class StockSuggestionStore(OrderingDbContext db, CoverageStore coverage, RepProductStore products)
{
    public const int RecentOrders = 3;

    /// <summary>
    ///     Merges the location's last stock check with its latest accepted orders. Products that the rep may not
    ///     see are left out. Returns null unless the rep owns the location now.
    /// </summary>
    public async Task<SuggestedStock?> ReadAsync(
        int locationId, string repId, CancellationToken cancellationToken = default)
    {
        if (await coverage.ReadOwnershipAsync(locationId, repId, cancellationToken) != RepOwnership.Current)
            return null;

        // Stock that was mentioned on the phone is not a stock check.
        var lastCheck = await db.Calls.AsNoTracking()
            .Where(call => call.LocationId == locationId && call.Channel == CallChannel.InPerson &&
                call.StockLines.Any())
            .OrderByDescending(call => call.CapturedAtUtc)
            .ThenByDescending(call => call.Id)
            .Select(call => new
            {
                call.CapturedAtUtc,
                Lines = call.StockLines.Select(line => new { line.ProductId, line.Count, line.IsLow }).ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);
        Dictionary<Guid, (int? Count, bool IsLow)> lastLines =
            lastCheck?.Lines.ToDictionary(line => line.ProductId, line => (line.Count, line.IsLow)) ?? [];

        List<Guid> ordered = await db.LocationOrders.AsNoTracking()
            .Where(order => order.LocationId == locationId && order.State == LocationOrderState.Accepted)
            .OrderByDescending(order => order.CapturedAtUtc)
            .ThenByDescending(order => order.Id)
            .Take(RecentOrders)
            .SelectMany(order => order.Lines)
            .Select(line => line.ProductId)
            .Distinct()
            .ToListAsync(cancellationToken);

        SuggestedProduct[] suggested =
        [
            .. (await products.ReadAsync(repId, [.. lastLines.Keys.Union(ordered)], cancellationToken))
                .Select(product => new SuggestedProduct(
                    product.Id,
                    product.Sku,
                    product.Name,
                    lastLines.ContainsKey(product.Id),
                    lastLines.GetValueOrDefault(product.Id).Count,
                    lastLines.GetValueOrDefault(product.Id).IsLow,
                    ordered.Contains(product.Id)))
        ];

        // A call holds a limited number of products. The last stock check comes first, so that nothing falls off
        // the list only because the location ordered a lot.
        return new SuggestedStock(
            lastCheck is null ? null : BusinessCalendar.ToLocal(lastCheck.CapturedAtUtc),
            [
                .. suggested.OrderByDescending(product => product.WasOnLastCheck)
                    .ThenBy(product => product.Sku, StringComparer.Ordinal)
                    .Take(CallLimits.MaxStockLines)
                    .OrderBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(product => product.Sku, StringComparer.Ordinal)
            ]);
    }
}

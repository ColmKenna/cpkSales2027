using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;

namespace Sales.Api.Features.Visits;

/// <summary>
///     A product to count, with why it is suggested. LastCount and WasLow are what the last stock check said, with
///     what follow-up calls added since. A product that was on it with neither was "Not checked".
///     LastUnit is what LastCount is in, which the product can have changed from since.
/// </summary>
internal sealed record SuggestedProduct(
    Guid Id,
    string Sku,
    string Name,
    bool WasOnLastCheck,
    decimal? LastCount,
    UnitOfMeasure LastUnit,
    bool WasLow,
    bool IsOnRecentOrder);

/// <summary>
///     The list that a stock check starts from, by product name. LastCheckedAt is in the reps' local time, or null
///     when the location has never had a stock check.
/// </summary>
internal sealed record SuggestedStock(DateTimeOffset? LastCheckedAt, IReadOnlyList<SuggestedProduct> Items);

/// <summary>
///     What a follow-up call starts from: the call that it adds to, and the products that nobody has checked on that
///     call or its follow-ups, by product name.
/// </summary>
internal sealed record FollowUpStart(LinkedCall Original, IReadOnlyList<SuggestedProduct> NotChecked);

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

        // Stock that was mentioned on the phone is not a stock check. Neither is a follow-up, which only adds to one.
        var lastCheck = await db.Calls.AsNoTracking()
            .Where(call => call.LocationId == locationId && call.Channel == CallChannel.InPerson &&
                call.FollowUpOfId == null && call.StockLines.Any())
            .OrderByDescending(call => call.CapturedAtUtc)
            .ThenByDescending(call => call.Id)
            .Select(call => new { call.Id, call.CapturedAtUtc })
            .FirstOrDefaultAsync(cancellationToken);

        // A follow-up can add to an older call than the last stock check. What it found is still the latest.
        int? lastCheckId = lastCheck?.Id;
        DateTimeOffset since = lastCheck?.CapturedAtUtc ?? DateTimeOffset.MinValue;
        var checks = await db.Calls.AsNoTracking()
            .Where(call => call.LocationId == locationId && call.StockLines.Any() &&
                (call.Id == lastCheckId ||
                 (call.FollowUpOfId != null && call.CapturedAtUtc >= since &&
                  (call.Channel == CallChannel.InPerson || call.FollowUpOf!.Channel == CallChannel.InPerson))))
            .OrderBy(call => call.CapturedAtUtc)
            .ThenBy(call => call.Id)
            .Select(call => new
            {
                call.CapturedAtUtc,
                call.Channel,
                Lines = call.StockLines.Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow, line.Unit))
                    .ToList()
            })
            .ToListAsync(cancellationToken);
        Dictionary<Guid, StockEntry> lastLines = StockReadings.Combine(checks.SelectMany(check => check.Lines));
        DateTimeOffset? lastCheckedAt = checks.LastOrDefault(check => check.Channel == CallChannel.InPerson)?.CapturedAtUtc;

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
                    lastLines.GetValueOrDefault(product.Id)?.Count,
                    lastLines.GetValueOrDefault(product.Id)?.Unit ?? product.Measure.Unit,
                    lastLines.GetValueOrDefault(product.Id)?.IsLow == true,
                    ordered.Contains(product.Id)))
        ];

        // A call holds a limited number of products. The last stock check comes first, so that nothing falls off
        // the list only because the location ordered a lot.
        return new SuggestedStock(
            lastCheckedAt is { } at ? BusinessCalendar.ToLocal(at) : null,
            [
                .. suggested.OrderByDescending(product => product.WasOnLastCheck)
                    .ThenBy(product => product.Sku, StringComparer.Ordinal)
                    .Take(CallLimits.MaxProducts)
                    .OrderBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(product => product.Sku, StringComparer.Ordinal)
            ]);
    }

    /// <summary>
    ///     Reads what a follow-up to a call starts from. Following up a follow-up adds to the first call. Returns
    ///     null unless the rep owns the location now and the call was made there.
    /// </summary>
    public async Task<FollowUpStart?> ReadFollowUpAsync(
        int locationId, string repId, int callId, CancellationToken cancellationToken = default)
    {
        if (await coverage.ReadOwnershipAsync(locationId, repId, cancellationToken) != RepOwnership.Current)
            return null;

        int originalId = await db.Calls
            .Where(call => call.Id == callId && call.LocationId == locationId)
            .Select(call => call.FollowUpOfId ?? call.Id)
            .SingleOrDefaultAsync(cancellationToken);
        var calls = await db.Calls.AsNoTracking()
            .Where(call => call.Id == originalId || call.FollowUpOfId == originalId)
            .OrderBy(call => call.CapturedAtUtc)
            .ThenBy(call => call.Id)
            .Select(call => new
            {
                call.Id,
                call.Channel,
                call.CapturedAtUtc,
                call.RepId,
                RepName = call.Rep.Name,
                Lines = call.StockLines.Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow, line.Unit))
                    .ToList()
            })
            .ToListAsync(cancellationToken);
        if (calls.Find(call => call.Id == originalId) is not { } original)
            return null;

        Guid[] notChecked =
        [
            .. StockReadings.Combine(calls.SelectMany(call => call.Lines)).Values
                .Where(StockReadings.IsNotChecked)
                .Select(line => line.ProductId)
        ];
        return new FollowUpStart(
            new LinkedCall(
                original.Id,
                original.Channel,
                BusinessCalendar.ToLocal(original.CapturedAtUtc),
                original.RepId == repId ? null : original.RepName),
            [
                .. (await products.ReadAsync(repId, notChecked, cancellationToken))
                    .OrderBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(product => product.Sku, StringComparer.Ordinal)
                    .Take(CallLimits.MaxProducts)
                    .Select(product => new SuggestedProduct(
                        product.Id, product.Sku, product.Name, true, null, product.Measure.Unit, false, false))
            ]);
    }
}

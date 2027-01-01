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

/// <summary>A call that is not itself a follow-up, with what nobody has checked on it or on its follow-ups.</summary>
internal sealed record FollowedUpCall(LinkedCall Original, IReadOnlyList<Guid> NotChecked);

/// <summary>Suggests what to count at a location, from what any rep last counted there and what it has ordered.</summary>
internal sealed class StockSuggestionStore(OrderingDbContext db, CoverageStore coverage, RepProductStore products)
{
    public const int RecentOrders = 3;

    /// <summary>
    ///     Merges the location's last stock check with its latest accepted orders. Products that the rep may not
    ///     see are left out. Returns null unless the location is assigned to the rep now.
    /// </summary>
    public async Task<SuggestedStock?> ReadAsync(
        int locationId, string repId, CancellationToken cancellationToken = default) =>
        await coverage.IsAssignedAsync(locationId, repId, cancellationToken)
            ? (await ReadAtAsync([locationId], repId, cancellationToken))[locationId]
            : null;

    /// <summary>Does the same for each of these locations, which the caller knows to be the rep's.</summary>
    public async Task<IReadOnlyDictionary<int, SuggestedStock>> ReadAtAsync(
        IReadOnlyCollection<int> locationIds, string repId, CancellationToken cancellationToken = default)
    {
        // Stock that was mentioned on the phone is not a stock check. Neither is a follow-up, which only adds to one.
        IQueryable<Call> withStock = db.Calls.AsNoTracking()
            .Where(call => locationIds.Contains(call.LocationId) && call.StockLines.Any());
        IQueryable<Call> stockChecks =
            withStock.Where(call => call.Channel == CallChannel.InPerson && call.FollowUpOfId == null);

        // A follow-up can add to an older call than the last stock check. What it found is still the latest.
        var checks = await withStock
            .Where(call => call.FollowUpOfId == null
                ? call.Channel == CallChannel.InPerson && !stockChecks.Any(later =>
                    later.LocationId == call.LocationId &&
                    (later.CapturedAtUtc > call.CapturedAtUtc ||
                     (later.CapturedAtUtc == call.CapturedAtUtc && later.Id > call.Id)))
                : (call.Channel == CallChannel.InPerson || call.FollowUpOf!.Channel == CallChannel.InPerson) &&
                    !stockChecks.Any(later =>
                        later.LocationId == call.LocationId && later.CapturedAtUtc > call.CapturedAtUtc))
            .OrderBy(call => call.CapturedAtUtc)
            .ThenBy(call => call.Id)
            .Select(call => new
            {
                call.LocationId,
                call.CapturedAtUtc,
                call.Channel,
                Lines = call.StockLines.Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow, line.Unit))
                    .ToList()
            })
            .ToListAsync(cancellationToken);
        var checksAt = checks.ToLookup(check => check.LocationId);

        ILookup<int, Guid> orderedAt = (await db.Locations.AsNoTracking()
                .Where(l => locationIds.Contains(l.Id))
                .SelectMany(l => db.LocationOrders
                    .Where(order => order.LocationId == l.Id && order.State == LocationOrderState.Accepted)
                    .OrderByDescending(order => order.CapturedAtUtc)
                    .ThenByDescending(order => order.Id)
                    .Take(RecentOrders))
                .SelectMany(order => order.Lines, (order, line) => new { order.LocationId, line.ProductId })
                .Distinct()
                .ToListAsync(cancellationToken))
            .ToLookup(line => line.LocationId, line => line.ProductId);

        Guid[] productIds =
        [
            .. checks.SelectMany(check => check.Lines).Select(line => line.ProductId)
                .Union(orderedAt.SelectMany(products => products))
        ];
        Dictionary<Guid, RepProduct> visible = (await products.ReadAsync(repId, productIds, cancellationToken))
            .ToDictionary(product => product.Id);
        return locationIds.ToDictionary(id => id, id =>
        {
            Dictionary<Guid, StockEntry> lastLines =
                StockReadings.Combine(checksAt[id].SelectMany(check => check.Lines));
            HashSet<Guid> ordered = [.. orderedAt[id]];
            DateTimeOffset? lastCheckedAt =
                checksAt[id].LastOrDefault(check => check.Channel == CallChannel.InPerson)?.CapturedAtUtc;

            // A call holds a limited number of products. The last stock check comes first, so that nothing falls off
            // the list only because the location ordered a lot.
            return new SuggestedStock(
                lastCheckedAt is { } at ? BusinessCalendar.ToLocal(at) : null,
                [
                    .. lastLines.Keys.Union(ordered)
                        .Select(productId => visible.GetValueOrDefault(productId))
                        .OfType<RepProduct>()
                        .Select(product => Suggest(product, lastLines.GetValueOrDefault(product.Id), ordered))
                        .OrderByDescending(product => product.WasOnLastCheck)
                        .ThenBy(product => product.Sku, StringComparer.Ordinal)
                        .Take(CallLimits.MaxProducts)
                        .OrderBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(product => product.Sku, StringComparer.Ordinal)
                ]);
        });

        static SuggestedProduct Suggest(RepProduct product, StockEntry? last, HashSet<Guid> ordered) => new(
            product.Id,
            product.Sku,
            product.Name,
            last is not null,
            last?.Count,
            last?.Unit ?? product.Measure.Unit,
            last?.IsLow == true,
            ordered.Contains(product.Id));
    }

    /// <summary>
    ///     Reads what a follow-up to a call starts from. Following up a follow-up adds to the first call. Returns
    ///     null unless the location is assigned to the rep now and the call was made there.
    /// </summary>
    public async Task<FollowUpStart?> ReadFollowUpAsync(
        int locationId, string repId, int callId, CancellationToken cancellationToken = default)
    {
        if (!await coverage.IsAssignedAsync(locationId, repId, cancellationToken))
            return null;

        int originalId = await db.Calls
            .Where(call => call.Id == callId && call.LocationId == locationId)
            .Select(call => call.FollowUpOfId ?? call.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (!(await ReadFollowedUpAsync([originalId], repId, cancellationToken))
                .TryGetValue(originalId, out FollowedUpCall? followedUp))
            return null;

        return new FollowUpStart(
            followedUp.Original,
            [
                .. (await products.ReadAsync(repId, [.. followedUp.NotChecked], cancellationToken))
                    .OrderBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(product => product.Sku, StringComparer.Ordinal)
                    .Take(CallLimits.MaxProducts)
                    .Select(product => new SuggestedProduct(
                        product.Id, product.Sku, product.Name, true, null, product.Measure.Unit, false, false))
            ]);
    }

    /// <summary>Reads what follow-ups to calls add to, by the id of the call. None of the calls is a follow-up.</summary>
    public async Task<IReadOnlyDictionary<int, FollowedUpCall>> ReadFollowedUpAsync(
        int[] originalIds, string repId, CancellationToken cancellationToken = default)
    {
        var calls = await db.Calls.AsNoTracking()
            .Where(call => originalIds.Contains(call.Id) || originalIds.Contains(call.FollowUpOfId!.Value))
            .OrderBy(call => call.CapturedAtUtc)
            .ThenBy(call => call.Id)
            .Select(call => new
            {
                call.Id,
                OriginalId = call.FollowUpOfId ?? call.Id,
                call.Channel,
                call.CapturedAtUtc,
                call.RepId,
                RepName = call.Rep.Name,
                Lines = call.StockLines.Select(line => new StockEntry(line.ProductId, line.Count, line.IsLow, line.Unit))
                    .ToList()
            })
            .ToListAsync(cancellationToken);
        return calls.GroupBy(call => call.OriginalId).ToDictionary(linked => linked.Key, linked =>
        {
            var original = linked.Single(call => call.Id == linked.Key);
            return new FollowedUpCall(
                new LinkedCall(
                    original.Id,
                    original.Channel,
                    BusinessCalendar.ToLocal(original.CapturedAtUtc),
                    original.RepId == repId ? null : original.RepName),
                [
                    .. StockReadings.Combine(linked.SelectMany(call => call.Lines)).Values
                        .Where(StockReadings.IsNotChecked)
                        .Select(line => line.ProductId)
                ]);
        });
    }
}

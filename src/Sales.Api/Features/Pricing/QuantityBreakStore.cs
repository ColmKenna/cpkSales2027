using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Pricing;

/// <summary>
///     A price that is not above a quantity break, so that the break may never apply. With a quantity it is a break from
///     fewer, with a tier's name it is that tier's price, and with neither it is the base price.
/// </summary>
/// <param name="OtherTiers">How many more tiers are not above the break either.</param>
internal sealed record PriceNotAbove(
    decimal Price, decimal? FromQuantity = null, string? TierName = null, int OtherTiers = 0);

/// <param name="IsInUse">Whether the product is sold by the break's unit now. Otherwise the break has no effect.</param>
/// <param name="NotAbove">Why the break may never apply, or null when it can for every customer.</param>
internal sealed record QuantityBreakEntry(
    decimal FromQuantity, decimal Price, UnitOfMeasure Unit, bool IsInUse, PriceNotAbove? NotAbove);

internal enum AddQuantityBreakStatus
{
    Added,
    ProductNotFound,

    /// <summary>The product is sold by another unit than the caller saw.</summary>
    UnitChanged,

    /// <summary>The break starts at the least that can be ordered or below it, so it would replace the base price.</summary>
    NotAboveMinimum,

    /// <summary>The product has a break from this quantity already.</summary>
    DuplicateQuantity
}

internal readonly record struct AddQuantityBreakResult(AddQuantityBreakStatus Status, QuantityBreakEntry? Break = null);

/// <summary>
///     Reads, adds and removes the quantity breaks of a product. Changes count at once for drafts. Submitted orders keep
///     their prices.
/// </summary>
internal sealed class QuantityBreakStore(OrderingDbContext db)
{
    /// <summary>Lists a product's breaks, smallest quantity first, with those that are not in use at the end.</summary>
    public async Task<IReadOnlyList<QuantityBreakEntry>> ListAsync(
        Guid productId, CancellationToken cancellationToken = default)
    {
        List<QuantityBreak> breaks = await db.QuantityBreaks.AsNoTracking()
            .Where(b => b.ProductId == productId)
            .ToListAsync(cancellationToken);
        if (breaks.Count == 0)
            return [];

        var product = await db.CatalogItems.AsNoTracking()
            .Where(item => item.Id == productId)
            .Select(item => new { item.UnitPrice, item.Unit })
            .SingleAsync(cancellationToken);
        TierCandidate[] tiers = await ReadTierPricesAsync(productId, product.UnitPrice, product.Unit, cancellationToken);
        QuantityBreak[] inUse = [.. breaks.Where(b => b.Unit == product.Unit).OrderBy(b => b.FromQuantity)];
        return
        [
            .. inUse.Select(b => new QuantityBreakEntry(b.FromQuantity, b.Price, b.Unit, true, FindNotAbove(b))),
            .. breaks.Where(b => b.Unit != product.Unit).OrderBy(b => b.Unit).ThenBy(b => b.FromQuantity)
                .Select(b => new QuantityBreakEntry(b.FromQuantity, b.Price, b.Unit, false, null))
        ];

        // The base price and other breaks count for everybody, so they say more than a tier does.
        PriceNotAbove? FindNotAbove(QuantityBreak added)
        {
            if (product.UnitPrice <= added.Price)
                return new PriceNotAbove(product.UnitPrice);
            if (inUse.Where(b => b.FromQuantity < added.FromQuantity && b.Price <= added.Price).MinBy(b => b.Price)
                is { } smaller)
                return new PriceNotAbove(smaller.Price, FromQuantity: smaller.FromQuantity);

            TierCandidate[] lower = [.. tiers.Where(tier => tier.Price <= added.Price)];
            return lower is [{ } lowest, ..]
                ? new PriceNotAbove(lowest.Price, TierName: lowest.TierName, OtherTiers: lower.Length - 1)
                : null;
        }
    }

    /// <param name="unit">The unit that the caller saw, which the quantity and the price are for.</param>
    public async Task<AddQuantityBreakResult> AddAsync(
        Guid productId,
        decimal fromQuantity,
        decimal price,
        UnitOfMeasure unit,
        CancellationToken cancellationToken = default)
    {
        var product = await db.CatalogItems.AsNoTracking()
            .Where(item => item.Id == productId)
            .Select(item => new { item.Unit, item.MinimumQuantity })
            .SingleOrDefaultAsync(cancellationToken);
        if (product is null)
            return new AddQuantityBreakResult(AddQuantityBreakStatus.ProductNotFound);
        if (product.Unit != unit)
            return new AddQuantityBreakResult(AddQuantityBreakStatus.UnitChanged);
        if (fromQuantity <= product.MinimumQuantity)
            return new AddQuantityBreakResult(AddQuantityBreakStatus.NotAboveMinimum);

        IQueryable<QuantityBreak> same = Matching(productId, fromQuantity, unit);
        if (await same.AnyAsync(cancellationToken))
            return new AddQuantityBreakResult(AddQuantityBreakStatus.DuplicateQuantity);

        // Two requests can both get this far. The key lets one in.
        bool added = await db.TryInsertAsync(
            new QuantityBreak { ProductId = productId, FromQuantity = fromQuantity, Price = price, Unit = unit },
            () => same.AnyAsync(cancellationToken),
            cancellationToken);
        return added
            ? new AddQuantityBreakResult(
                AddQuantityBreakStatus.Added,
                (await ListAsync(productId, cancellationToken))
                .SingleOrDefault(b => b.Unit == unit && b.FromQuantity == fromQuantity))
            : new AddQuantityBreakResult(AddQuantityBreakStatus.DuplicateQuantity);
    }

    /// <summary>Returns false when the product has no such break.</summary>
    public async Task<bool> RemoveAsync(
        Guid productId, decimal fromQuantity, UnitOfMeasure unit, CancellationToken cancellationToken = default) =>
        await Matching(productId, fromQuantity, unit).ExecuteDeleteAsync(cancellationToken) > 0;

    private IQueryable<QuantityBreak> Matching(Guid productId, decimal fromQuantity, UnitOfMeasure unit) =>
        db.QuantityBreaks.Where(b => b.ProductId == productId && b.Unit == unit && b.FromQuantity == fromQuantity);

    /// <summary>What the product costs in every tier, whether or not a customer has it, lowest first.</summary>
    private async Task<TierCandidate[]> ReadTierPricesAsync(
        Guid productId, decimal basePrice, UnitOfMeasure unit, CancellationToken cancellationToken)
    {
        var tiers = await db.PriceTiers.AsNoTracking()
            .Select(tier => new
            {
                tier.Name,
                tier.PercentOff,
                Own = db.PriceTierProducts
                    .Where(own => own.TierId == tier.Id && own.ProductId == productId)
                    .Select(own => new { own.FixedPrice, own.PercentOff, own.Unit })
                    .SingleOrDefault()
            })
            .ToListAsync(cancellationToken);
        return
        [
            .. tiers.Select(tier => new TierCandidate(tier.Name, TierPricing.Resolve(
                    basePrice,
                    unit,
                    tier.PercentOff,
                    tier.Own is null ? TierTerms.None : new TierTerms(tier.Own.FixedPrice, tier.Own.PercentOff),
                    tier.Own?.Unit)))
                .OrderBy(tier => tier.Price)
                .ThenBy(tier => tier.TierName, StringComparer.OrdinalIgnoreCase)
        ];
    }
}

using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Pricing;

/// <param name="PercentOff">Null for a price-list tier.</param>
/// <param name="ProductCount">How many products the tier has its own price for.</param>
/// <param name="DriftedCount">How many of its fixed prices were set when the product had another base price.</param>
internal sealed record PriceTierSummary(int Id, string Name, decimal? PercentOff, int ProductCount, int DriftedCount);

/// <summary>What a product costs in a tier.</summary>
/// <param name="Product">The product with its base price.</param>
/// <param name="Own">The tier's own terms for the product.</param>
/// <param name="OwnUnit">The unit that those terms were set for. Null when there are none.</param>
/// <param name="BasePriceWhenSet">What the base price was when a fixed price was set. Null without a fixed price.</param>
/// <param name="Price">The price that the tier gives, for one of the product's current unit.</param>
internal sealed record TierPrice(
    CatalogItemSummary Product, TierTerms Own, UnitOfMeasure? OwnUnit, decimal? BasePriceWhenSet, decimal Price);

/// <summary>A tier with products and their prices. Next is the SKU of the last one, when there are more.</summary>
internal sealed record PriceTierPrices(PriceTierSummary Tier, IReadOnlyList<TierPrice> Prices, string? Next);

/// <param name="Terms">What the tier's terms for the product become. None takes them away.</param>
/// <param name="Unit">The unit that the terms are for, which must be the product's.</param>
/// <param name="Replaces">The terms that the caller saw.</param>
internal sealed record TierTermsChange(Guid ProductId, TierTerms Terms, UnitOfMeasure Unit, TierTerms Replaces);

internal enum ChangePriceTierStatus
{
    Saved,
    NotFound,
    DuplicateName,

    /// <summary>A price-list tier has no % off, and a percentage tier always has one.</summary>
    WrongKind,

    /// <summary>A product is sold by another unit than the one that a fixed price is for.</summary>
    UnitChanged,

    /// <summary>The terms are not the ones that the caller saw.</summary>
    TermsChanged
}

/// <summary>
///     Lists, adds and renames Price Tiers, and sets the prices in them. A name is unique, ignoring case. Every price is
///     worked out when it is read, so it follows the base price.
/// </summary>
internal sealed class PriceTierStore(OrderingDbContext db)
{
    // Read in full, not in pages: there are only as many as there are kinds of agreement.
    public async Task<IReadOnlyList<PriceTierSummary>> ListAsync(CancellationToken cancellationToken = default) =>
        await Summaries(db.PriceTiers.AsNoTracking().OrderBy(tier => tier.NormalizedName))
            .ToListAsync(cancellationToken);

    /// <summary>Returns null when another tier already has the name.</summary>
    /// <param name="percentOff">Null to add a price-list tier.</param>
    public async Task<PriceTierSummary?> AddAsync(
        string name, decimal? percentOff, CancellationToken cancellationToken = default)
    {
        var tier = new PriceTier { Name = name, NormalizedName = NameRules.Normalize(name), PercentOff = percentOff };
        bool added = await db.TryInsertAsync(
            tier,
            () => db.PriceTiers.AnyAsync(t => t.NormalizedName == tier.NormalizedName, cancellationToken),
            cancellationToken);
        return added ? new PriceTierSummary(tier.Id, name, percentOff, 0, 0) : null;
    }

    public async Task<ChangePriceTierStatus> RenameAsync(
        int tierId, string name, CancellationToken cancellationToken = default)
    {
        if (await db.PriceTiers.SingleOrDefaultAsync(tier => tier.Id == tierId, cancellationToken) is not { } tier)
            return ChangePriceTierStatus.NotFound;

        string normalizedName = NameRules.Normalize(name);
        tier.Name = name;
        tier.NormalizedName = normalizedName;
        bool renamed = await db.TrySaveAsync(
            () => db.PriceTiers.AnyAsync(
                other => other.Id != tierId && other.NormalizedName == normalizedName, cancellationToken),
            cancellationToken);
        return renamed ? ChangePriceTierStatus.Saved : ChangePriceTierStatus.DuplicateName;
    }

    /// <summary>Changes what a percentage tier takes off every product that it has no other price for.</summary>
    public async Task<ChangePriceTierStatus> SetPercentOffAsync(
        int tierId, decimal percentOff, CancellationToken cancellationToken = default)
    {
        int saved = await db.PriceTiers
            .Where(tier => tier.Id == tierId && tier.PercentOff != null)
            .ExecuteUpdateAsync(tier => tier.SetProperty(t => t.PercentOff, percentOff), cancellationToken);
        if (saved > 0)
            return ChangePriceTierStatus.Saved;

        return await db.PriceTiers.AnyAsync(tier => tier.Id == tierId, cancellationToken)
            ? ChangePriceTierStatus.WrongKind
            : ChangePriceTierStatus.NotFound;
    }

    /// <summary>
    ///     Reads one page of the products that the tier has its own price for. Returns null when there is no such tier.
    /// </summary>
    public async Task<PriceTierPrices?> FindAsync(
        int tierId, string? afterSku, CancellationToken cancellationToken = default)
    {
        IQueryable<CatalogItem> products = db.CatalogItems.Where(item =>
            db.PriceTierProducts.Any(own => own.TierId == tierId && own.ProductId == item.Id));
        if (!string.IsNullOrEmpty(afterSku))
            products = products.Where(item => string.Compare(item.Sku, afterSku) > 0);
        return await PriceAsync(tierId, products, cancellationToken);
    }

    /// <summary>
    ///     Reads what products cost in the tier, whether or not it has its own price for them. Products that don't exist
    ///     are left out. Returns null when there is no such tier.
    /// </summary>
    /// <param name="productIds">At most <see cref="PriceTierRules.MaxProductsAtOnce" />.</param>
    public Task<PriceTierPrices?> PriceAsync(
        int tierId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default) =>
        PriceAsync(tierId, db.CatalogItems.Where(item => productIds.Contains(item.Id)), cancellationToken);

    /// <summary>
    ///     Sets or takes away the tier's own terms for some products, all together or not at all. Repeating a change that
    ///     was saved works.
    /// </summary>
    /// <param name="changes">At most one for each product.</param>
    public Task<ChangePriceTierStatus> SetTermsAsync(
        int tierId, IReadOnlyCollection<TierTermsChange> changes, CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            Guid[] ids = [.. changes.Select(change => change.ProductId)];
            if (await db.PriceTiers.AsNoTracking().SingleOrDefaultAsync(t => t.Id == tierId, cancellation) is not { } tier)
                return ChangePriceTierStatus.NotFound;
            var products = await db.CatalogItems
                .Where(item => ids.Contains(item.Id))
                .ToDictionaryAsync(item => item.Id, item => new { item.Unit, item.UnitPrice }, cancellation);
            if (products.Count < changes.Count)
                return ChangePriceTierStatus.NotFound;
            if (tier.PercentOff is null && changes.Any(change => change.Terms.PercentOff is not null))
                return ChangePriceTierStatus.WrongKind;

            Dictionary<Guid, PriceTierProduct> saved = await db.PriceTierProducts
                .Where(own => own.TierId == tierId && ids.Contains(own.ProductId))
                .ToDictionaryAsync(own => own.ProductId, cancellation);
            foreach (TierTermsChange change in changes)
            {
                UnitOfMeasure unit = products[change.ProductId].Unit;
                if (change.Terms.FixedPrice is not null && change.Unit != unit)
                    return ChangePriceTierStatus.UnitChanged;

                PriceTierProduct? own = saved.GetValueOrDefault(change.ProductId);
                TierTerms current = own is null ? TierTerms.None : new TierTerms(own.FixedPrice, own.PercentOff);
                if (current == change.Terms && (own?.FixedPrice is null || own.Unit == unit))
                    continue;
                if (current != change.Replaces)
                    return ChangePriceTierStatus.TermsChanged;

                if (change.Terms == TierTerms.None)
                {
                    db.PriceTierProducts.Remove(own!);
                    continue;
                }

                if (own is null)
                {
                    own = new PriceTierProduct { TierId = tierId, ProductId = change.ProductId };
                    db.PriceTierProducts.Add(own);
                }

                own.FixedPrice = change.Terms.FixedPrice;
                own.PercentOff = change.Terms.PercentOff;
                own.Unit = unit;
                own.BasePriceWhenSet = change.Terms.FixedPrice is null ? null : products[change.ProductId].UnitPrice;
            }

            await db.SaveChangesAsync(cancellation);
            return ChangePriceTierStatus.Saved;
        }, cancellationToken);

    private async Task<PriceTierPrices?> PriceAsync(
        int tierId, IQueryable<CatalogItem> products, CancellationToken cancellationToken)
    {
        PriceTierSummary? tier = await Summaries(db.PriceTiers.Where(t => t.Id == tierId))
            .SingleOrDefaultAsync(cancellationToken);
        if (tier is null)
            return null;

        const int limit = PriceTierRules.MaxProductsAtOnce;
        var rows = await products.AsNoTracking()
            .OrderBy(item => item.Sku)
            .Take(limit + 1)
            .Select(item => new
            {
                Product = new CatalogItemSummary(
                    item.Id, item.Sku, item.Name, item.UnitPrice,
                    new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep)),
                Own = db.PriceTierProducts
                    .Where(own => own.TierId == tierId && own.ProductId == item.Id)
                    .Select(own => new { own.FixedPrice, own.PercentOff, own.Unit, own.BasePriceWhenSet })
                    .SingleOrDefault()
            })
            .ToListAsync(cancellationToken);
        string? next = CursorPagination.TrimLookahead(rows, limit) ? rows[^1].Product.Sku : null;
        return new PriceTierPrices(
            tier,
            [
                .. rows.Select(row =>
                {
                    TierTerms own = row.Own is null
                        ? TierTerms.None
                        : new TierTerms(row.Own.FixedPrice, row.Own.PercentOff);
                    return new TierPrice(
                        row.Product,
                        own,
                        row.Own?.Unit,
                        row.Own?.BasePriceWhenSet,
                        TierPricing.Resolve(
                            row.Product.UnitPrice, row.Product.Measure.Unit, tier.PercentOff, own, row.Own?.Unit));
                })
            ],
            next);
    }

    private IQueryable<PriceTierSummary> Summaries(IQueryable<PriceTier> tiers) =>
        tiers.Select(tier => new PriceTierSummary(
            tier.Id,
            tier.Name,
            tier.PercentOff,
            db.PriceTierProducts.Count(own => own.TierId == tier.Id),
            // A price for another unit than the product's is not in use, so it has not drifted.
            db.PriceTierProducts.Count(own => own.TierId == tier.Id && own.Unit == own.Product.Unit &&
                own.FixedPrice != null && own.BasePriceWhenSet != own.Product.UnitPrice)));
}

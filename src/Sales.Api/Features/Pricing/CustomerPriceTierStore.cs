using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Pricing;

/// <param name="Product">The product with its base price.</param>
internal sealed record SamplePrice(CatalogItemSummary Product, CustomerPrice Customer);

/// <summary>A customer's tiers with every tier to choose from.</summary>
/// <param name="LocationCount">How many locations the tiers count for.</param>
/// <param name="AssignedIds">The tiers that the customer has.</param>
/// <param name="Sample">What some products cost the customer now. Empty without tiers.</param>
internal sealed record CustomerPriceTiers(
    CustomerSummary Customer,
    int LocationCount,
    IReadOnlyList<PriceTierSummary> Tiers,
    IReadOnlyList<int> AssignedIds,
    IReadOnlyList<SamplePrice> Sample);

internal enum SetCustomerPriceTiersStatus
{
    Saved,
    CustomerNotFound,
    UnknownTier,

    /// <summary>The customer no longer has the tiers that the caller saw.</summary>
    TiersChanged
}

/// <summary>
///     Reads and replaces the tiers that a customer has. Its locations have no tiers of their own, so a change counts for
///     all of them at once. Submitted orders keep their prices.
/// </summary>
internal sealed class CustomerPriceTierStore(OrderingDbContext db, PriceTierStore tiers)
{
    /// <summary>How many of the products that a tier has its own price for the sample shows.</summary>
    public const int SampleFromEachTier = 3;

    /// <summary>How many products the sample is filled up to.</summary>
    public const int SampleSize = 10;

    /// <summary>Returns null when the customer does not exist.</summary>
    public async Task<CustomerPriceTiers?> FindAsync(int customerId, CancellationToken cancellationToken = default)
    {
        var customer = await db.Customers.AsNoTracking()
            .Where(c => c.Id == customerId && !c.IsProspect)
            .Select(c => new
            {
                Summary = new CustomerSummary(c.Id, c.Name),
                LocationCount = db.Locations.Count(location => location.CustomerId == customerId)
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (customer is null)
            return null;

        List<int> assigned = await ReadAssignedAsync(customerId, cancellationToken);
        return new CustomerPriceTiers(
            customer.Summary,
            customer.LocationCount,
            await tiers.ListAsync(cancellationToken),
            assigned,
            await ReadSampleAsync(customerId, assigned, cancellationToken));
    }

    /// <summary>
    ///     Replaces all of the customer's tiers. Nothing is saved unless the customer still has the ones that the caller
    ///     saw. Saving what is there already always works.
    /// </summary>
    public Task<SetCustomerPriceTiersStatus> SetAsync(
        int customerId,
        IReadOnlyCollection<int> tierIds,
        IReadOnlyCollection<int> replaces,
        CancellationToken cancellationToken = default) =>
        db.InSerializableTransactionAsync(async cancellation =>
        {
            if (!await db.Customers.AnyAsync(c => c.Id == customerId && !c.IsProspect, cancellation))
                return SetCustomerPriceTiersStatus.CustomerNotFound;

            HashSet<int> saved = [.. await ReadAssignedAsync(customerId, cancellation)];
            if (saved.SetEquals(tierIds))
                return SetCustomerPriceTiersStatus.Saved;
            if (!saved.SetEquals(replaces))
                return SetCustomerPriceTiersStatus.TiersChanged;

            // Compared here and not in the query, so that the size of a request does not matter to the database.
            List<int> known = await db.PriceTiers.Select(tier => tier.Id).ToListAsync(cancellation);
            if (tierIds.Except(known).Any())
                return SetCustomerPriceTiersStatus.UnknownTier;

            db.CustomerPriceTiers.RemoveRange(saved.Except(tierIds).Select(Link));
            db.CustomerPriceTiers.AddRange(tierIds.Except(saved).Select(Link));
            await db.SaveChangesAsync(cancellation);
            return SetCustomerPriceTiersStatus.Saved;

            CustomerPriceTier Link(int tierId) => new() { CustomerId = customerId, TierId = tierId };
        }, cancellationToken);

    private Task<List<int>> ReadAssignedAsync(int customerId, CancellationToken cancellationToken) =>
        db.CustomerPriceTiers
            .Where(link => link.CustomerId == customerId)
            .OrderBy(link => link.Tier.NormalizedName)
            .Select(link => link.TierId)
            .ToListAsync(cancellationToken);

    /// <summary>
    ///     Prices a few products of each tier, because those differ most, and then others that show its default. Only
    ///     products that can be on an order are in the sample.
    /// </summary>
    private async Task<IReadOnlyList<SamplePrice>> ReadSampleAsync(
        int customerId, List<int> tierIds, CancellationToken cancellationToken)
    {
        if (tierIds.Count == 0)
            return [];

        List<CatalogItemSummary> products = [];
        foreach (int tierId in tierIds)
        {
            await AddAsync(
                item => db.PriceTierProducts.Any(own => own.TierId == tierId && own.ProductId == item.Id &&
                    (own.FixedPrice == null || own.Unit == item.Unit)),
                SampleFromEachTier);
        }

        if (products.Count < SampleSize)
            await AddAsync(item => true, SampleSize - products.Count);

        IReadOnlyDictionary<Guid, CustomerPrice> prices = await db.PriceForCustomerAsync(
            db.Customers.Where(c => c.Id == customerId).Select(c => c.Id),
            [.. products.Select(p => new PricedProduct(p.Id, p.UnitPrice, p.Measure.Unit))],
            cancellationToken);
        return
        [
            .. products.OrderBy(product => product.Sku, StringComparer.Ordinal)
                .Select(product => new SamplePrice(product, prices[product.Id]))
        ];

        async Task AddAsync(Expression<Func<CatalogItem, bool>> filter, int count)
        {
            Guid[] chosen = [.. products.Select(product => product.Id)];
            products.AddRange(await db.OrderableItems().AsNoTracking()
                .Where(filter)
                .Where(item => !chosen.Contains(item.Id))
                .OrderBy(item => item.Sku)
                .Take(count)
                .Select(item => new CatalogItemSummary(
                    item.Id, item.Sku, item.Name, item.UnitPrice,
                    new ProductMeasure(item.Unit, item.MinimumQuantity, item.QuantityStep)))
                .ToListAsync(cancellationToken));
        }
    }
}

using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Pricing;

/// <summary>A tier that a customer has. It counts for all of the customer's locations, also those added later.</summary>
internal sealed class CustomerPriceTier
{
    public required int CustomerId { get; init; }
    public Customer Customer { get; init; } = null!;
    public required int TierId { get; init; }
    public PriceTier Tier { get; init; } = null!;
}

/// <summary>A product as <see cref="CustomerPricing" /> needs it: its base price now, for one of its unit.</summary>
internal readonly record struct PricedProduct(Guid Id, decimal BasePrice, UnitOfMeasure Unit);

internal static class CustomerPricing
{
    /// <summary>Works out what products cost a customer now, by product id.</summary>
    /// <param name="customerId">A query for the customer's id.</param>
    public static async Task<IReadOnlyDictionary<Guid, CustomerPrice>> PriceForCustomerAsync(
        this OrderingDbContext db,
        IQueryable<int> customerId,
        IReadOnlyCollection<PricedProduct> products,
        CancellationToken cancellationToken)
    {
        Guid[] ids = [.. products.Select(product => product.Id)];
        var tiers = await db.CustomerPriceTiers.AsNoTracking()
            .Where(link => customerId.Contains(link.CustomerId))
            .Select(link => new
            {
                link.Tier.Name,
                link.Tier.PercentOff,
                Own = db.PriceTierProducts
                    .Where(own => own.TierId == link.TierId && ids.Contains(own.ProductId))
                    .Select(own => new { own.ProductId, own.FixedPrice, own.PercentOff, own.Unit })
                    .ToList()
            })
            .ToListAsync(cancellationToken);
        var priced = tiers.ConvertAll(tier => new
        {
            tier.Name, tier.PercentOff, Own = tier.Own.ToDictionary(own => own.ProductId)
        });

        return products.ToDictionary(
            product => product.Id,
            product => CustomerPrice.Choose(product.BasePrice, priced.Select(tier =>
            {
                var own = tier.Own.GetValueOrDefault(product.Id);
                return new TierCandidate(tier.Name, TierPricing.Resolve(
                    product.BasePrice,
                    product.Unit,
                    tier.PercentOff,
                    own is null ? TierTerms.None : new TierTerms(own.FixedPrice, own.PercentOff),
                    own?.Unit));
            })));
    }
}

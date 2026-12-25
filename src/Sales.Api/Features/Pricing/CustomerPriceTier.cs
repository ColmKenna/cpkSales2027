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

/// <summary>What one of a customer's tiers asks for a product. It can be the base price, or even more.</summary>
internal sealed record TierCandidate(string TierName, decimal Price);

/// <summary>
///     What one of a product costs a customer: the lowest of its base price and the price in each tier. A larger quantity
///     can cost less for each, with a <see cref="QuantityBreak" />.
/// </summary>
/// <param name="TierName">The tier that gives the price, or null when no tier is below the base price.</param>
/// <param name="Candidates">What each of the customer's tiers asks, lowest first.</param>
internal sealed record CustomerPrice(decimal Price, string? TierName, IReadOnlyList<TierCandidate> Candidates)
{
    public static CustomerPrice Choose(decimal basePrice, IEnumerable<TierCandidate> tiers)
    {
        // Every tier starts from the base price, so discounts are never added together.
        TierCandidate[] candidates =
            [.. tiers.OrderBy(tier => tier.Price).ThenBy(tier => tier.TierName, StringComparer.OrdinalIgnoreCase)];
        return candidates is [{ } lowest, ..] && lowest.Price < basePrice
            ? new CustomerPrice(lowest.Price, lowest.TierName, candidates)
            : new CustomerPrice(basePrice, null, candidates);
    }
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

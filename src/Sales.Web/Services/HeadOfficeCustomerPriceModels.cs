namespace Sales.Web.Services;

/// <summary>What one of a Customer's Price Tiers asks for a product. It can be the Base Price, or even more.</summary>
public sealed record TierCandidateDto(string TierName, decimal Price);

/// <summary>What a product costs a Customer: the lowest of its Base Price and the price in each tier.</summary>
/// <param name="TierName">The tier that gives the price, or null when it is the Base Price.</param>
/// <param name="Candidates">What each of the Customer's tiers asks, lowest first.</param>
public sealed record CustomerPriceDto(decimal Price, string? TierName, TierCandidateDto[] Candidates);

public sealed record SamplePriceDto(CatalogItemDto Product, CustomerPriceDto Customer)
{
    public string CandidatesText => string.Join(
        "; ", Customer.Candidates.Select(candidate => $"{candidate.TierName} {candidate.Price:C}"));

    /// <summary>What the Customer pays and why, such as "€8.50 (Suncare Deal)".</summary>
    public string PriceText =>
        $"{Units.PriceText(Customer.Price, Product.Measure.Unit)} ({Customer.TierName ?? "Base Price"})";
}

/// <param name="LocationCount">How many Locations the tiers count for.</param>
/// <param name="Tiers">Every tier, to choose from.</param>
/// <param name="AssignedIds">The tiers that the Customer has.</param>
/// <param name="Sample">What some products cost the Customer now. Empty without tiers.</param>
public sealed record CustomerPriceTiersDto(
    CustomerDto Customer, int LocationCount, PriceTierDto[] Tiers, int[] AssignedIds, SamplePriceDto[] Sample);

public sealed record SetCustomerPriceTiersDto(int[] TierIds, int[] Replaces);

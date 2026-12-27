namespace Sales.Web.Services;

public sealed record BuyerProduct(Guid Id, string Sku, string Name, MeasureDto Measure, decimal UnitPrice,
    string Availability, DateOnly? ExpectedBack, BuyerProduct[] Replacements)
{
    public string Status => DescribeStatus(Availability, ExpectedBack);

    internal static string DescribeStatus(string availability, DateOnly? expectedBack) => availability switch
    {
        "Active" => "Available",
        "RunOut" => "While stocks last",
        "Discontinuing" => "Being discontinued",
        "TemporarilyUnavailable" when expectedBack is { } day => $"Back in stock around {day:d MMM yyyy}",
        "TemporarilyUnavailable" => "Temporarily unavailable",
        _ => "Unavailable"
    };

    /// <summary>The quantities that make it cheaper, smallest first. Each has a lower price than the ones before it.</summary>
    public PriceStepDto[] Breaks { get; init; } = [];

    /// <summary>The product as the pages of reps price it, without anything that customers may not know.</summary>
    internal RepProductDto Priced => new(Id, Sku, Name, UnitPrice, Measure, Availability) { Breaks = Breaks };

    public bool IsOrderable => Priced.IsOrderable;
}

public sealed record BuyerMatch(BuyerProduct Product, bool Curated);
public sealed record BuyerCatalogue(BuyerMatch[] Items, CategoryMatchDto[] Categories, bool More, bool Landing);

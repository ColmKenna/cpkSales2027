namespace Sales.Web.Services;

public sealed record BuyerProduct(Guid Id, string Sku, string Name, MeasureDto Measure, decimal UnitPrice,
    string Availability, DateOnly? ExpectedBack, BuyerProduct[] Replacements)
{
    public string Status => Availability switch
    {
        "Active" => "Available",
        "RunOut" => "While stocks last",
        "Discontinuing" => "Being discontinued",
        "TemporarilyUnavailable" when ExpectedBack is { } day => $"Back in stock around {day:d MMM yyyy}",
        "TemporarilyUnavailable" => "Temporarily unavailable",
        _ => "Unavailable"
    };
}

public sealed record BuyerMatch(BuyerProduct Product, bool Curated);
public sealed record BuyerCatalogue(BuyerMatch[] Items, CategoryMatchDto[] Categories, bool More, bool Landing);

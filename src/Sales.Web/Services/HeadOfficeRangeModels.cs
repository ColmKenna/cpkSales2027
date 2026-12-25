namespace Sales.Web.Services;

public sealed record RangeDto(int Id, string Name, int ProductCount, bool IsArchived);

/// <param name="Available">How many of its products can be ordered now.</param>
public sealed record RangeAvailabilityDto(RangeDto Range, int Available)
{
    /// <summary>How many can't be ordered now, including those that are Temporarily Unavailable.</summary>
    public int Unavailable => Range.ProductCount - Available;
}

/// <summary>An active Range, and whether the product being read is in it.</summary>
public sealed record ProductRangeChoiceDto(int Id, string Name, bool HasProduct);

public sealed record RangeDetailsDto(RangeDto Range, ProductMatchesDto Products);

/// <param name="Unavailable">How many products are in no other active Range, so that they can no longer be ordered.</param>
/// <param name="StayOnSale">How many products are also in another active Range. Retired ones are in neither number.</param>
public sealed record RangeArchiveImpactDto(int Unavailable, int StayOnSale);

/// <param name="Locations">How many Locations had some of the product when it was last counted there.</param>
/// <param name="RecentOrders">How many Orders with the product were Accepted in the last 30 days.</param>
/// <param name="OpenOrders">How many Draft and Pending Orders have the product.</param>
public sealed record UnavailableProductDto(
    Guid Id, string Sku, string Name, int Locations, int RecentOrders, int OpenOrders)
{
    /// <summary>The products that replace it.</summary>
    public LinkedProductDto[] ReplacedBy { get; init; } = [];
}

/// <summary>What archiving a Range would do.</summary>
/// <param name="OpenOrders">How many Draft and Pending Orders have a product that becomes Unavailable.</param>
/// <param name="Products">The products that become Unavailable, most stocked first. A very long list is cut.</param>
public sealed record RangeArchivePreviewDto(
    RangeDto Range, RangeArchiveImpactDto Impact, int OpenOrders, UnavailableProductDto[] Products);

/// <param name="WasArchived">False when the Range was Active already, so that nothing changed.</param>
/// <param name="BackOnSale">How many of its products were in no active Range before, and can be ordered again.</param>
public sealed record UnarchivedRangeDto(int Id, string Name, bool WasArchived, int BackOnSale);

/// <param name="Added">How many of the products were not in the Range before.</param>
public sealed record AddedToRangeDto(int Id, string Name, int Added);

/// <param name="WasRemoved">False when the product was not in the Range.</param>
/// <param name="IsUnavailable">Whether the product cannot be ordered now, because it is in no active Range or is retired.</param>
public sealed record RemovedFromRangeDto(int Id, string Name, bool WasRemoved, bool IsUnavailable);

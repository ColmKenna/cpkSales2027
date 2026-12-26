namespace Sales.Web.Services;

public sealed record CategoryLinkDto(int Id, string Name);
public sealed record MovedProductsDto(int Count, CategoryLinkDto Destination)
{
    /// <summary>What happened, for the person who chose the products.</summary>
    /// <param name="chosen">How many products they chose.</param>
    public string Describe(int chosen)
    {
        if (Count == 0)
            return "Nothing was moved, because those products are no longer in this category.";

        string moved = $"Moved {Count} {(Count == 1 ? "product" : "products")} to {Destination.Name}.";
        return (chosen - Count) switch
        {
            <= 0 => moved,
            1 => $"{moved} 1 other was no longer in this category.",
            int others => $"{moved} {others} others were no longer in this category."
        };
    }
}

/// <param name="Path">From the top of the tree to the category that moves.</param>
/// <param name="Destination">From the top of the tree to the new parent. Empty for the top itself.</param>
/// <param name="Status">Allowed, AlreadyThere, InsideItself, DestinationArchived or DuplicateName.</param>
public sealed record CategoryMoveDto(
    CategoryLinkDto[] Path, CategoryLinkDto[] Destination, string Status, int Subcategories, int Products);

/// <param name="Path">From the top of the tree to the category that is archived.</param>
/// <param name="Destination">From the top of the tree to where its products go. Empty before it is chosen.</param>
/// <param name="Status">Allowed, AlreadyArchived, NeedsDestination, DestinationInside or DestinationArchived.</param>
/// <param name="Subcategories">How many are archived along with it, at every level.</param>
/// <param name="Products">How many go to the destination, from every level.</param>
public sealed record CategoryArchiveDto(
    CategoryLinkDto[] Path, CategoryLinkDto[] Destination, string Status, int Subcategories, int Products);
public sealed record SubcategoryDto(int Id, string Name, int ProductsBeneath, bool IsArchived);
public sealed record CategoryPageDto(
    CategoryLinkDto[] Path,
    int ProductsBeneath,
    int ProductsHere,
    SubcategoryDto[] Subcategories,
    CatalogItemDto[] Products,
    string? Next,
    bool IsArchived,
    bool IsParentArchived);
/// <param name="Path">From the top of the tree to the category that the products are directly in.</param>
/// <param name="Matching">How many products match the search, on every page.</param>
/// <param name="Next">The SKU to continue after. Null on the last page.</param>
public sealed record CategoryProductsDto(CategoryLinkDto[] Path, int Matching, CatalogItemDto[] Products, string? Next);
public sealed record BasePriceDto(decimal Price, string Unit, DateTimeOffset? EffectiveFromUtc);
public sealed record ScheduledPriceDto(decimal Price, DateOnly StartsOn);
public sealed record CancelledPriceDto(DateOnly StartsOn);

/// <summary>
///     A price that is not above a quantity break. With a quantity it is a break from fewer, with a tier's name it is
///     that tier's price, and with neither it is the Base Price.
/// </summary>
/// <param name="OtherTiers">How many more tiers are not above the break either.</param>
public sealed record PriceNotAboveDto(decimal Price, decimal? FromQuantity, string? TierName, int OtherTiers);

/// <param name="IsInUse">Whether the product is sold by the break's unit now. Otherwise the break has no effect.</param>
/// <param name="NotAbove">Why the break may never apply, or null when it can for every Customer.</param>
public sealed record QuantityBreakDto(
    decimal FromQuantity, decimal Price, string Unit, bool IsInUse, PriceNotAboveDto? NotAbove)
{
    public string QuantityText => Units.BreakQuantityText(FromQuantity, Unit);
    public string PriceText => Units.PriceText(Price, Unit);
    public string Text => Units.BreakText(FromQuantity, Price, Unit);

    /// <summary>Warns that the break may never apply, or returns null.</summary>
    public string? Warning => NotAbove switch
    {
        null => null,
        { TierName: { } tier, OtherTiers: var others } =>
            $"It may never apply to Customers with {tier}" +
            $"{(others == 0 ? "" : others == 1 ? " or 1 other Price Tier" : $" or {others} other Price Tiers")}. " +
            $"In {tier}, the price is {Units.PriceText(NotAbove.Price, Unit)} for any quantity.",
        { FromQuantity: { } from } =>
            $"It may never apply, because {Units.BreakText(from, NotAbove.Price, Unit)} is not more expensive.",
        _ => $"It may never apply, because the Base Price of {Units.PriceText(NotAbove.Price, Unit)} is not more expensive."
    };
}

public sealed record RemovedQuantityBreakDto(decimal FromQuantity, string Unit);
public sealed record ProductRestrictionDto(int? RestrictionGroupId);
public sealed record WatchedProductDto(bool IsWatched, string? Note);
public sealed record ProductListItemDto(int Id, string Name, bool IsArchived);

/// <summary>An entry of a product list, with how many products have it.</summary>
public sealed record ProductListSummaryDto(int Id, string Name, bool IsArchived, int ProductCount)
{
    public bool IsUsed => ProductCount > 0;
}

public sealed record ProductClassificationDto(
    int? ProfileId, int[] AttributeIds, int? PrimaryBrandId, int[] AlternativeBrandIds, int? SupplierId);

/// <summary>The entries that a product's classification can use: every active one, and the product's own.</summary>
public sealed record ClassificationChoicesDto(
    ProductListItemDto[] Profiles,
    ProductListItemDto[] Attributes,
    ProductListItemDto[] Brands,
    ProductListItemDto[] Suppliers);
/// <param name="Quantity">What there was to sell when run-out began.</param>
/// <param name="Remaining">What has not been ordered since. Below zero when more was ordered than there was.</param>
public sealed record RunOutDto(decimal Quantity, decimal Remaining, DateTimeOffset Since);
/// <param name="HasPassed">Whether the day is over, so that reps and customers no longer see it.</param>
public sealed record ExpectedBackDto(DateOnly Day, bool HasPassed);
/// <param name="Availability">Active, Discontinuing, RunOut, TemporarilyUnavailable or Unavailable.</param>
/// <param name="MarkedAs">What Head Office chose, or Unavailable once the product is retired. It shows only while the product is not Unavailable.</param>
/// <param name="RunOut">Null unless the product is marked as RunOut.</param>
/// <param name="ExpectedBack">Null unless the product is marked as TemporarilyUnavailable with a day.</param>
public sealed record ProductDetailsDto(
    CatalogItemDto Item,
    string Availability,
    string MarkedAs,
    RunOutDto? RunOut,
    ExpectedBackDto? ExpectedBack,
    CategoryLinkDto[] CategoryPath,
    BasePriceDto[] Prices,
    ScheduledPriceDto[] ScheduledPrices,
    QuantityBreakDto[] QuantityBreaks,
    int? RestrictionGroupId,
    RestrictionGroupDto[] RestrictionGroups,
    ProductClassificationDto Classification,
    ClassificationChoicesDto Choices,
    ProductRangeChoiceDto[] Ranges,
    ProductReplacementsDto Replacements)
{
    public bool IsUnavailable => Availability == AvailabilityNames.Unavailable;

    public bool IsWatched { get; init; }
    public string? WatchedNote { get; init; }

    /// <summary>Whether the product was retired, which makes it unavailable whatever its Ranges are.</summary>
    public bool IsRetired => MarkedAs == AvailabilityNames.Unavailable;

    /// <summary>Whether nothing is left of a product in run-out, which makes it unavailable whatever its Ranges are.</summary>
    public bool IsSoldOut => RunOut is { Remaining: <= 0m };

    /// <summary>What reps and customers read about the product while it is temporarily unavailable.</summary>
    public string BackInStockText =>
        AvailabilityNames.BackInStock(ExpectedBack is { HasPassed: false } expected ? expected.Day : null);
}

/// <summary>A product that replaces another one, or is replaced by it.</summary>
/// <param name="Availability">Active, Discontinuing, RunOut, TemporarilyUnavailable or Unavailable.</param>
public sealed record LinkedProductDto(Guid Id, string Sku, string Name, string Availability)
{
    /// <summary>The state to show beside the name, or null when the product is Active.</summary>
    public string? StateText =>
        Availability == AvailabilityNames.Active ? null : AvailabilityNames.Text(Availability);
}

/// <param name="ReplacedBy">The products that replace it.</param>
/// <param name="Replaces">The products that it replaces.</param>
public sealed record ProductReplacementsDto(LinkedProductDto[] ReplacedBy, LinkedProductDto[] Replaces);
public sealed record ReplacementLinkDto(Guid ProductId, Guid ReplacementId);
public sealed record MarkedProductDto(string MarkedAs);

/// <summary>What retiring a product would do.</summary>
/// <param name="Ranges">The names of the active Ranges that it is in, and stays in.</param>
public sealed record ProductRetirementDto(UnavailableProductDto Product, string[] Ranges);
public sealed record RetiredProductDto(Guid Id);
public sealed record CategoryMatchDto(int Id, string[] Path, bool IsArchived);
public sealed record CategoryMatchesDto(CategoryMatchDto[] Items, bool HasMore);

/// <summary>What to find products by. A product must match every part that is given.</summary>
/// <param name="BrandId">The product's primary brand or one of its alternative brands.</param>
/// <param name="CategoryId">The category that the product is in or beneath.</param>
/// <param name="NotInRangeId">A Range that the product is not in.</param>
internal sealed record ProductSearchDto(
    string? Text, int? BrandId, int? SupplierId, int? CategoryId, bool IncludeUnavailable = false, int? NotInRangeId = null);

/// <param name="CategoryPath">Names from the top of the tree. Empty for a product without a category.</param>
/// <param name="Availability">Active, Discontinuing, RunOut, TemporarilyUnavailable or Unavailable.</param>
public sealed record ProductMatchDto(
    CatalogItemDto Item, string[] CategoryPath, string? PrimaryBrand, string Availability)
{
    public string AvailabilityText => AvailabilityNames.Text(Availability);
}

/// <param name="Matching">How many products match the search, on every page.</param>
/// <param name="Next">The SKU to continue after. Null on the last page.</param>
public sealed record ProductMatchesDto(int Matching, ProductMatchDto[] Items, string? Next);

/// <summary>What a search can be narrowed by.</summary>
public sealed record SearchChoicesDto(
    ProductListItemDto[] Brands, ProductListItemDto[] Suppliers, CategoryMatchDto[] Categories);
public sealed record FoundProductsDto(ProductMatchesDto Products, SearchChoicesDto Choices);

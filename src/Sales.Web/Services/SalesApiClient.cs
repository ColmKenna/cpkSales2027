using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.WebUtilities;

namespace Sales.Web.Services;

public sealed record CatalogItemDto(Guid Id, string Sku, string Name, decimal UnitPrice, MeasureDto Measure)
{
    public string PriceText => Units.PriceText(UnitPrice, Measure.Unit);
}

/// <summary>The states that a product can be in, and what reps and customers read about them.</summary>
public static class AvailabilityNames
{
    public const string Active = "Active";
    public const string Discontinuing = "Discontinuing";
    public const string RunOut = "RunOut";
    public const string TemporarilyUnavailable = "TemporarilyUnavailable";
    public const string Unavailable = "Unavailable";

    /// <summary>What pages call a state.</summary>
    public static string Text(string availability) => availability switch
    {
        RunOut => "Run-out",
        TemporarilyUnavailable => "Temporarily Unavailable",
        _ => availability
    };

    /// <summary>What to say about a product that is temporarily unavailable.</summary>
    /// <param name="expectedBack">
    ///     Around when it should be back, if that is known. It is less than a year away, so it needs no year.
    /// </param>
    internal static string BackInStock(DateOnly? expectedBack) => expectedBack is { } day
        ? $"Back in stock around {day.ToString("d MMMM", CultureInfo.InvariantCulture)}"
        : "Temporarily out of stock";

    /// <summary>What to say about a product that can be ordered, or null when there is nothing to say.</summary>
    /// <param name="runOutRemaining">How much is left of a product in run-out, in the unit, when that is known.</param>
    internal static string? Notice(string availability, decimal? runOutRemaining, string unit) => availability switch
    {
        Discontinuing => "Being discontinued",
        RunOut => "Limited stock, no restock — not guaranteed until confirmed by head office" +
            (runOutRemaining is { } remaining ? $". About {Units.Describe(remaining, unit)} left" : null),
        _ => null
    };
}

/// <summary>A product as the public catalogue shows it.</summary>
/// <param name="Availability">Active, Discontinuing, RunOut or TemporarilyUnavailable.</param>
/// <param name="RunOutRemaining">How much is left of a product in run-out. Null for any other.</param>
/// <param name="ExpectedBack">Around when a product that is temporarily unavailable should be back, when that is known.</param>
public sealed record PublicCatalogItemDto(
    Guid Id,
    string Sku,
    string Name,
    decimal UnitPrice,
    MeasureDto Measure,
    string Availability,
    decimal? RunOutRemaining = null,
    DateOnly? ExpectedBack = null)
{
    public bool IsOrderable => Availability != AvailabilityNames.TemporarilyUnavailable;

    public string PriceText => Units.PriceText(UnitPrice, Measure.Unit);

    /// <summary>The name, and what customers should know before they order the product.</summary>
    public string Label => Notice is { } notice ? $"{Name} ({notice})" : Name;

    private string? Notice => IsOrderable
        ? AvailabilityNames.Notice(Availability, RunOutRemaining, Measure.Unit)
        : AvailabilityNames.BackInStock(ExpectedBack);
}

public sealed record OrderDto(
    Guid Id,
    string CustomerSubjectId,
    Guid CatalogItemId,
    string ItemName,
    decimal Quantity,
    string Unit,
    decimal UnitPrice,
    decimal TotalPrice,
    DateTimeOffset CreatedAtUtc)
{
    public string QuantityText => Units.Describe(Quantity, Unit);
}

public sealed record CreateOrderDto(Guid CatalogItemId, decimal Quantity);

public sealed record ApiInfoDto(string Service, string Architecture, string[] Modules, DateTimeOffset ServerTimeUtc);

public sealed record CatalogPageDto(IReadOnlyList<PublicCatalogItemDto> Items, string? NextCursor);

public sealed record OrderPageDto(IReadOnlyList<OrderDto> Items, string? NextCursor);

public sealed record ApiCallResult<T>(bool Succeeded, T? Value, string? ErrorMessage)
{
    internal HttpStatusCode? StatusCode { get; init; }

    /// <summary>The caller's current staff roles, when a role-protected endpoint reported them.</summary>
    internal string[]? StaffRoles { get; init; }
}

public sealed record PlaceDto(int Id, string Name);
public sealed record GeographyDto(PlaceDto? Region, PlaceDto? County, PlaceDto[] Items, string? Next);

public sealed record TownDto(int Id, string Name, string County, string Region);
public sealed record TownMatchesDto(TownDto[] Items, bool HasMore);

public sealed record CustomerDto(int Id, string Name);
public sealed record CustomerListDto(CustomerDto[] Items, string? Next);
public sealed record LocationDto(int Id, string Name, TownDto Town);
public sealed record CustomerDetailsDto(CustomerDto Customer, LocationDto[] Locations, int? Next);

public sealed record ContactDto(int Id, string Name);
public sealed record LocationDetailsDto(
    CustomerDto Customer, LocationDto Location, int? MainContactId, ContactDto[] Contacts, ContactDto[] OtherContacts);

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
public sealed record RestrictionGroupDto(int Id, string Name, bool IsArchived, int ProductCount, int RepCount)
{
    public bool IsUsed => ProductCount > 0 || RepCount > 0;
}
public sealed record RepPermissionsDto(string Id, string Name, string? Email, string[] ActiveGroups);
public sealed record PermissionChangeDto(string Rep, string Group);

/// <param name="IsActive">Null when the rep has no permission for the group.</param>
public sealed record GroupPermissionDto(int Id, string Name, bool IsArchived, bool? IsActive, int DraftLines);
public sealed record RepPermissionDetailsDto(string Id, string Name, GroupPermissionDto[] Groups);
public sealed record ProductRestrictionDto(int? RestrictionGroupId);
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
/// <param name="MarkedAs">What Head Office chose, which is never Unavailable. It shows only while the product is not Unavailable.</param>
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
    int? RestrictionGroupId,
    RestrictionGroupDto[] RestrictionGroups,
    ProductClassificationDto Classification,
    ClassificationChoicesDto Choices,
    ProductRangeChoiceDto[] Ranges)
{
    public bool IsUnavailable => Availability == AvailabilityNames.Unavailable;

    /// <summary>Whether nothing is left of a product in run-out, which makes it unavailable whatever its Ranges are.</summary>
    public bool IsSoldOut => RunOut is { Remaining: <= 0m };

    /// <summary>What reps and customers read about the product while it is temporarily unavailable.</summary>
    public string BackInStockText =>
        AvailabilityNames.BackInStock(ExpectedBack is { HasPassed: false } expected ? expected.Day : null);
}
public sealed record MarkedProductDto(string MarkedAs);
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

public sealed record RangeDto(int Id, string Name, int ProductCount, bool IsArchived);

/// <summary>An active Range, and whether the product being read is in it.</summary>
public sealed record ProductRangeChoiceDto(int Id, string Name, bool HasProduct);

public sealed record RangeDetailsDto(RangeDto Range, ProductMatchesDto Products);

/// <param name="Unavailable">How many products are in no other active Range, so that they can no longer be ordered.</param>
/// <param name="StayOnSale">How many products are also in another active Range.</param>
public sealed record RangeArchiveImpactDto(int Unavailable, int StayOnSale);

/// <param name="Locations">How many Locations had some of the product when it was last counted there.</param>
/// <param name="RecentOrders">How many Orders with the product were Accepted in the last 30 days.</param>
/// <param name="OpenOrders">How many Draft and Pending Orders have the product.</param>
public sealed record UnavailableProductDto(
    Guid Id, string Sku, string Name, int Locations, int RecentOrders, int OpenOrders);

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
/// <param name="IsUnavailable">Whether removing it left the product in no active Range.</param>
public sealed record RemovedFromRangeDto(int Id, string Name, bool WasRemoved, bool IsUnavailable);

public sealed record RepDto(string Id, string Name, string? Email)
{
    /// <summary>The name with the email address, because two reps can have the same name.</summary>
    public string Label => Email is null || Email == Name ? Name : $"{Name} ({Email})";
}

public sealed record EffectiveOwnerDto(string RepId, string RepName, string ViaLevel, string ViaName);

/// <param name="Level">Region, County, Town or Location.</param>
/// <param name="Customer">The customer that a location belongs to. Null for other places.</param>
public sealed record CoveredPlaceDto(int Id, string Level, string Name, string? Customer, EffectiveOwnerDto? Owner)
{
    public bool IsLocation => Level == "Location";
    public bool IsAssignedDirectly => Owner?.ViaLevel == Level;

    public string OwnerText => Owner is null ? "Unassigned"
        : IsAssignedDirectly ? $"{Owner.RepName} (assigned directly)"
        : $"{Owner.RepName} (via {Owner.ViaName})";
}

public sealed record TerritoryPageDto(CoveredPlaceDto[] Path, CoveredPlaceDto[] Items, string? Next);
public sealed record OwnedLocationsDto(string? RepId, string? RepName, int Count);
public sealed record AssignmentImpactDto(OwnedLocationsDto[] Moving, int Unchanged, OwnedLocationsDto[] Excepted);
public sealed record AssignmentFormDto(CoveredPlaceDto[] Path, RepDto[] Reps, RepDto? Rep, AssignmentImpactDto? Impact);
public sealed record AssignedPlaceDto(CoveredPlaceDto[] Path, RepDto Rep);
public sealed record ExpectedMoveDto(string? RepId, int Count);

/// <param name="State">Draft, Pending, Accepted or Cancelled.</param>
/// <param name="Despatched">How much was sent, as in <see cref="DespatchProgressNames" />.</param>
public sealed record RecordedOrderDto(int Id, string State, string Despatched)
{
    public string StateName => DespatchProgressNames.DescribeState(State, Despatched);

    public bool IsSubmitted => State != "Draft";

    /// <summary>What the rep who took the order can do with it, or null when they can only look at it.</summary>
    /// <param name="isAssigned">Whether the location is the rep's now. A draft elsewhere can only be deleted.</param>
    public string? DescribeAction(bool isAssigned) => State switch
    {
        "Draft" => isAssigned ? "Continue" : "Delete",
        "Pending" => "Edit",
        _ => null
    };
}

/// <param name="CallId">Null for an order that was not taken on a call today.</param>
/// <param name="Channel">InPerson or Phone for a call, and null without one.</param>
public sealed record RecordedActivityDto(
    DateTimeOffset At,
    int LocationId,
    string Location,
    string Customer,
    string Town,
    int? CallId,
    string? Channel,
    bool IsFollowUp,
    RecordedOrderDto[] Orders)
{
    /// <summary>What the call is called on the page, or null when there was none.</summary>
    public string? CallText => DescribeCall(Channel, IsFollowUp);

    internal static string? DescribeCall(string? channel, bool isFollowUp = false) => (channel, isFollowUp) switch
    {
        (null, _) => null,
        ("InPerson", false) => "In-person Call",
        ("InPerson", true) => "Follow-up in-person Call",
        (_, false) => $"{channel} Call",
        _ => $"Follow-up {channel.ToLowerInvariant()} Call"
    };
}

public sealed record RepDayDto(DateOnly Date, RecordedActivityDto[] Activities);

public sealed record RepLocationMatchDto(int Id, string Name, string Customer, string Town);
public sealed record RepLocationMatchesDto(RepLocationMatchDto[] Items, int? Next);

/// <param name="RepName">Who recorded it, or null when the signed-in rep did.</param>
public sealed record LocationActivityDto(
    DateTimeOffset At, string? RepName, int? CallId, string? Channel, bool IsFollowUp, RecordedOrderDto[] Orders)
{
    /// <summary>What the call is called on the page, or null when there was none.</summary>
    public string? CallText => RecordedActivityDto.DescribeCall(Channel, IsFollowUp);
}

/// <param name="IsAssigned">False when the rep owned the location before but does not now.</param>
public sealed record RepLocationDto(
    LocationDto Location, string Customer, string? MainContact, bool IsAssigned, LocationActivityDto[] Recent);

/// <param name="UnitPrice">The base price now, without tax.</param>
/// <param name="Availability">
///     Active, Discontinuing or RunOut, or TemporarilyUnavailable or Unavailable for a product that can be counted but
///     not ordered.
/// </param>
/// <param name="RunOutRemaining">How much is left of a product that Head Office put in run-out, when that is known.</param>
/// <param name="ExpectedBack">Around when a product that is temporarily unavailable should be back, when that is known.</param>
public sealed record RepProductDto(
    Guid Id,
    string Sku,
    string Name,
    decimal UnitPrice,
    MeasureDto Measure,
    string Availability,
    decimal? RunOutRemaining = null,
    DateOnly? ExpectedBack = null)
{
    /// <summary>Why a product cannot be ordered, to follow <see cref="AvailabilityText" /> or other words.</summary>
    public string UnavailableReason =>
        IsComingBack ? char.ToLowerInvariant(BackInStock[0]) + BackInStock[1..]
        : RunOutRemaining <= 0m ? "none left to order, and no restock"
        : "no longer in an active Range";

    /// <summary>What to say on its own about a product that cannot be ordered.</summary>
    public string UnavailableNotice => IsComingBack ? BackInStock : $"{AvailabilityText}: {UnavailableReason}";

    public string AvailabilityText => AvailabilityNames.Text(Availability);

    public bool IsOrderable => !IsComingBack && Availability != AvailabilityNames.Unavailable;

    private bool IsComingBack => Availability == AvailabilityNames.TemporarilyUnavailable;

    private string BackInStock => AvailabilityNames.BackInStock(ExpectedBack);

    /// <summary>What the rep should tell the customer about a product that can be ordered, or null.</summary>
    public string? Notice => AvailabilityNames.Notice(Availability, RunOutRemaining, Measure.Unit);
}

public sealed record RepProductMatchesDto(RepProductDto[] Items, bool HasMore);
public sealed record RepCategoryDto(int Id, string[] Path);
public sealed record RepRangeDto(int Id, string Name);

/// <param name="LastCount">Null when the last Stock Check did not have the product, or nobody counted it.</param>
/// <param name="LastUnit">What the last count is in.</param>
public sealed record SuggestedProductDto(
    Guid Id,
    string Sku,
    string Name,
    bool WasOnLastCheck,
    decimal? LastCount,
    string LastUnit,
    bool WasLow,
    bool IsOnRecentOrder)
{
    /// <summary>Why the product is on the list.</summary>
    public string SourceText => string.Join(", ", new[]
    {
        WasOnLastCheck ? $"Last Stock Check: {DescribeStock(LastCount, LastUnit, WasLow)}" : null,
        IsOnRecentOrder ? "Recent Order" : null
    }.OfType<string>());

    /// <summary>What a Stock Check says about a product.</summary>
    internal static string DescribeStock(decimal? count, string unit, bool isLow) => (count, isLow) switch
    {
        (null, false) => "Not checked",
        (null, true) => "Low, not counted",
        _ => $"{Units.Describe(count.Value, unit)}{(isLow ? ", Low" : null)}"
    };
}

/// <param name="LastCheckedAt">Null when the location has never had a Stock Check.</param>
public sealed record SuggestedStockDto(DateTimeOffset? LastCheckedAt, SuggestedProductDto[] Items);

/// <summary>Another call that a call is linked to.</summary>
/// <param name="Channel">InPerson or Phone.</param>
/// <param name="RepName">Who recorded it, or null when the signed-in rep did.</param>
public sealed record LinkedCallDto(int Id, string Channel, DateTimeOffset At, string? RepName);

/// <param name="Original">The call that the follow-up adds to.</param>
/// <param name="NotChecked">What nobody has checked on that call or its follow-ups.</param>
public sealed record FollowUpStartDto(LinkedCallDto Original, SuggestedProductDto[] NotChecked);

/// <param name="Unit">What the count is in, as the rep saw it.</param>
public sealed record StockEntryDto(Guid ProductId, decimal? Count, bool IsLow, string Unit);

/// <param name="Unit">What the quantity is in, as the rep saw it.</param>
public sealed record OrderEntryDto(Guid ProductId, decimal Quantity, string Unit);

/// <param name="ProductIds">Empty unless the note is linked to products.</param>
/// <param name="CategoryId">Null unless the note is linked to a category.</param>
public sealed record CompetitorNoteEntryDto(string? Text, CompetitorNoteLink Link, Guid[] ProductIds, int? CategoryId);

/// <param name="Channel">InPerson or Phone.</param>
/// <param name="Order">Saved as a draft Order on the Call, unless it is empty.</param>
/// <param name="FollowUpOf">The call that this one adds to, or null when it stands alone.</param>
public sealed record SaveCallDto(
    Guid SubmissionId, string Channel, string? PitchNotes, StockEntryDto[] Stock, OrderEntryDto[] Order,
    CompetitorNoteEntryDto[] CompetitorNotes, int? FollowUpOf);

public sealed record SavedCallDto(int Id, string Channel);

/// <param name="Number">Which of the notes on the call it is.</param>
public sealed record CompetitorNoteTextDto(int Number, string? Text);

/// <param name="Revision">The one that the rep was shown. The correction is refused if there is a later one.</param>
/// <param name="Channel">InPerson or Phone.</param>
/// <param name="Stock">What stays on the Call. A product that is left out is removed.</param>
/// <param name="CompetitorNotes">The notes that stay on the Call. One that is left out is removed.</param>
public sealed record CorrectCallDto(
    int Revision, string Channel, string? PitchNotes, StockEntryDto[] Stock, CompetitorNoteTextDto[] CompetitorNotes);

/// <param name="Product">
///     Null when the signed-in rep may no longer see it. On a submitted order, its measure keeps the unit of the line.
/// </param>
/// <param name="Unit">What the quantity is in.</param>
/// <param name="UnitPrice">Fixed on a submitted order. Today's on a draft, or null there without a product.</param>
/// <param name="UsualQuantity">What the location usually orders, given only when this is a lot more.</param>
/// <param name="NeedsNewQuantity">Whether how the product is sold changed, so that a draft cannot be submitted as it is.</param>
public sealed record DraftOrderLineDto(
    Guid ProductId,
    RepProductDto? Product,
    decimal Quantity,
    string Unit,
    decimal? UnitPrice,
    decimal? UsualQuantity,
    bool NeedsNewQuantity)
{
    public string QuantityText => Units.Describe(Quantity, Unit);

    /// <summary>
    ///     What the line costs, or null when nobody can tell: the rep may not see the product, or today's price is for
    ///     another unit than the quantity.
    /// </summary>
    public decimal? Total => UnitPrice is { } price && (Product is null || Product.Measure.Unit == Unit)
        ? Quantities.Cost(Quantity, price)
        : null;
}

/// <param name="Unit">What the count is in.</param>
/// <param name="WasRemoved">Whether the product was on this order and the rep took it off.</param>
public sealed record LowProductDto(RepProductDto Product, decimal? Count, string Unit, bool WasRemoved)
{
    public string StockText => SuggestedProductDto.DescribeStock(Count, Unit, isLow: true);
}

/// <param name="HasFollowUps">Whether it also has what follow-ups to the call found.</param>
public sealed record LowProductsDto(DateTimeOffset CalledAt, bool HasFollowUps, LowProductDto[] Items);

/// <param name="Id">Null when the order has not been started.</param>
/// <param name="State">Draft or Pending. Orders in other states cannot be opened here.</param>
/// <param name="CanEdit">False for a draft at a location that is no longer the rep's, which they can only delete.</param>
/// <param name="Low">What the order's call, or else the location's latest one with those it is linked to, marked low. Null without a call.</param>
public sealed record DraftOrderDto(
    int? Id,
    string State,
    bool CanEdit,
    LocationDto Location,
    DraftOrderLineDto[] Lines,
    LowProductsDto? Low,
    DateTimeOffset CutOffAt)
{
    public bool IsPending => State == "Pending";

    /// <summary>When the order stops being open to change, such as "24 Dec at 17:00".</summary>
    public string CutOffText => CutOffAt.ToString("d MMM 'at' HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>An order as a page showed it. The change is refused if the order has been submitted or closed since.</summary>
internal sealed record SeenOrder(int LocationId, int OrderId, bool IsPending)
{
    public string State => IsPending ? "Pending" : "Draft";
}

public sealed record ReviewedLineDto(Guid ProductId, decimal Quantity, decimal UnitPrice);
public sealed record ChangedOrderDto(int Id);

public sealed record SavedProductDto(string Sku, string Name);

/// <param name="Product">Null when the signed-in rep may not see it.</param>
/// <param name="Unit">What the count is in.</param>
public sealed record SavedStockLineDto(
    Guid ProductId, SavedProductDto? Product, decimal? Count, string Unit, bool IsLow)
{
    public string StockText => SuggestedProductDto.DescribeStock(Count, Unit, IsLow);

    /// <summary>Whether it was saved as Not checked.</summary>
    public bool IsNotChecked => Count is null && !IsLow;
}

/// <param name="Number">Tells the notes of one call apart. It stays the same when another note is removed.</param>
/// <param name="Products">Has a null for each product that the signed-in rep may not see.</param>
/// <param name="CategoryPath">Null when the note is not linked to a category, or the rep may not see it.</param>
public sealed record SavedCompetitorNoteDto(
    int Number, string Text, CompetitorNoteLink Link, SavedProductDto?[] Products, string[]? CategoryPath);

/// <param name="Revision">Goes up with every correction.</param>
/// <param name="IsAssigned">Whether the location is the signed-in rep's now.</param>
/// <param name="Channel">InPerson or Phone.</param>
/// <param name="RepName">Who recorded it, or null when the signed-in rep did.</param>
/// <param name="Original">The call that a follow-up adds to. Null when it is not a follow-up, or the rep may not see it.</param>
/// <param name="FollowUps">The calls that add to this one, earliest first.</param>
public sealed record SavedCallRecordDto(
    int Id,
    int Revision,
    LocationDto Location,
    bool IsAssigned,
    string Channel,
    DateTimeOffset At,
    string? RepName,
    string? PitchNotes,
    SavedStockLineDto[] Stock,
    SavedCompetitorNoteDto[] CompetitorNotes,
    RecordedOrderDto[] Orders,
    bool IsFollowUp,
    LinkedCallDto? Original,
    LinkedCallDto[] FollowUps)
{
    public string CallText => RecordedActivityDto.DescribeCall(Channel, IsFollowUp)!;

    /// <summary>Only the rep who recorded a Call can correct it.</summary>
    public bool CanEdit => RepName is null;

    public string StockHeading => Channel == "Phone" ? "Stock mentioned" : "Stock Check";
}

/// <summary>How much of an order the warehouse has sent, as the API names it.</summary>
internal static class DespatchProgressNames
{
    public const string Part = "Part";
    public const string All = "All";

    /// <summary>What an order's state is called on the page.</summary>
    public static string DescribeState(string state, string despatched) => despatched switch
    {
        Part => $"{state}, partly despatched",
        All => $"{state} (all despatched)",
        _ => state
    };

    /// <summary>What to add to an order in a list of one state, or null when nothing was sent.</summary>
    public static string? Describe(string despatched) => despatched switch
    {
        Part => "Partly despatched",
        All => "All despatched",
        _ => null
    };
}

public sealed record LineDespatchDto(DateOnly On, decimal Quantity);

/// <param name="Product">Null when the signed-in rep may not see it.</param>
/// <param name="Unit">What the quantity, the price and the despatches are in, as it was fixed for the order.</param>
/// <param name="UnitPrice">Without tax, as it was fixed for the order.</param>
/// <param name="Despatches">What was sent of it, earliest first, with one entry for each day.</param>
public sealed record SavedOrderLineDto(
    Guid ProductId,
    SavedProductDto? Product,
    decimal Quantity,
    string Unit,
    decimal UnitPrice,
    LineDespatchDto[] Despatches)
{
    /// <summary>How much was not sent yet.</summary>
    public decimal Outstanding => Quantity - Despatches.Sum(despatch => despatch.Quantity);

    public decimal Total => Quantities.Cost(Quantity, UnitPrice);

    /// <summary>What was ordered at which price, such as "2.5 kg at €4.80 per kg".</summary>
    public string OrderedText => $"{Units.Describe(Quantity, Unit)} at {Units.RateText(UnitPrice, Unit)}";
}

/// <param name="Channel">InPerson or Phone.</param>
public sealed record OrderCallDto(int Id, string Channel)
{
    public string CallText => RecordedActivityDto.DescribeCall(Channel)!;
}

/// <param name="State">Pending, Accepted or Cancelled.</param>
/// <param name="Despatched">How much was sent, as in <see cref="DespatchProgressNames" />.</param>
/// <param name="CutOffAt">When a pending order is accepted. Null for any other.</param>
/// <param name="RepName">Who took it, or null when the signed-in rep did.</param>
/// <param name="Call">Null when the order was taken without a call.</param>
public sealed record SavedOrderRecordDto(
    int Id,
    LocationDto Location,
    string State,
    string Despatched,
    DateTimeOffset TakenAt,
    DateTimeOffset? SubmittedAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? CutOffAt,
    string? RepName,
    OrderCallDto? Call,
    SavedOrderLineDto[] Lines)
{
    /// <summary>Only the rep who took the order can change it, until it is accepted.</summary>
    public bool CanEdit => RepName is null && State == "Pending";

    public string StateName => DespatchProgressNames.DescribeState(State, Despatched);

    /// <summary>What the state means for the location.</summary>
    public string? StateText => (State, Despatched) switch
    {
        ("Pending", _) => "Submitted, and waiting for the order cut-off.",
        (_, DespatchProgressNames.Part) => "The warehouse has sent some of this Order. The rest is outstanding.",
        (_, DespatchProgressNames.All) => "The warehouse has sent everything on this Order.",
        ("Accepted", _) => "Accepted at the order cut-off. It can no longer be changed.",
        ("Cancelled", _) => "Nothing on this Order will be supplied.",
        _ => null
    };

    public decimal Total => Lines.Sum(line => line.Total);
}

public sealed record HeadOfficeOrderDto(
    int Id, string Customer, string Location, string Town, string RepName, DateTimeOffset SubmittedAt,
    string Despatched);
public sealed record HeadOfficeOrderListDto(HeadOfficeOrderDto[] Items, int? Next);

/// <summary>The first and last day that a despatch recorded now can be for.</summary>
public sealed record DespatchWindowDto(DateOnly First, DateOnly Last);

public sealed record DespatchEntryDto(Guid ProductId, decimal Quantity);

/// <param name="Despatched">How much of the order was sent now, as in <see cref="DespatchProgressNames" />.</param>
public sealed record RecordedDespatchDto(string Despatched);

/// <param name="Revision">Goes up with every change. A despatch says which one it is for.</param>
/// <param name="State">Pending, Accepted or Cancelled.</param>
/// <param name="Despatched">How much was sent, as in <see cref="DespatchProgressNames" />.</param>
/// <param name="CutOffAt">When a pending order is accepted. Null for any other.</param>
/// <param name="DespatchWindow">Null when there is nothing to despatch.</param>
/// <param name="Lines">Head Office sees every product, so each line has one.</param>
public sealed record HeadOfficeOrderDetailsDto(
    int Id,
    int Revision,
    CustomerDto Customer,
    LocationDto Location,
    string State,
    string Despatched,
    string RepName,
    DateTimeOffset TakenAt,
    DateTimeOffset SubmittedAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? CutOffAt,
    DespatchWindowDto? DespatchWindow,
    SavedOrderLineDto[] Lines)
{
    public decimal Total => Lines.Sum(line => line.Total);

    public string StateName => DespatchProgressNames.DescribeState(State, Despatched);

    /// <summary>What a state means for Head Office.</summary>
    internal static string? DescribeState(string state) => state switch
    {
        "Accepted" => "Accepted at the order cut-off and released to the warehouse.",
        "Pending" => "Accepted automatically at the order cut-off. Until then, the rep can still change or cancel it.",
        "Cancelled" => "Cancelled by the rep before the order cut-off. Nothing will be supplied.",
        _ => null
    };
}

public sealed class SalesPublicApiClient(
    HttpClient httpClient, ILogger<SalesPublicApiClient> logger, ApiInfoCache apiInfoCache)
{
    public const int DefaultCatalogPageLimit = 50;
    public const string NextCursorHeaderName = SalesApiSender.NextCursorHeaderName;

    private readonly SalesApiSender _sender = new(httpClient, logger);

    public Task<ApiCallResult<CatalogPageDto>> GetCatalogPageAsync(
        int limit = DefaultCatalogPageLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        _sender.GetCursorPageAsync<PublicCatalogItemDto, CatalogPageDto>(
            "/api/v1/catalog/items",
            "Catalog API",
            limit,
            cursor,
            static (items, nextCursor) => new CatalogPageDto(items, nextCursor),
            cancellationToken);

    public Task<ApiInfoDto?> GetApiInfoAsync(CancellationToken cancellationToken) =>
        apiInfoCache.GetOrFetchAsync(FetchApiInfoAsync, cancellationToken);

    // Takes no cancellation token, because one visitor leaving must not end the request for the others.
    private async Task<ApiInfoDto?> FetchApiInfoAsync()
    {
        ApiCallResult<ApiInfoDto> result = await _sender.SendForValueAsync<ApiInfoDto>(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/info"), CancellationToken.None);
        return result.Value;
    }
}

public sealed class SalesAuthorizedApiClient(HttpClient httpClient, ILogger<SalesAuthorizedApiClient> logger)
{
    private const string GeographyPath = "/api/v1/staff/head-office/geography";
    private const string CustomersPath = "/api/v1/staff/head-office/customers";
    private const string CategoriesPath = "/api/v1/staff/head-office/categories";
    private const string ProductsPath = "/api/v1/staff/head-office/products";
    private const string RestrictionGroupsPath = "/api/v1/staff/head-office/restriction-groups";
    private const string ProductListsPath = "/api/v1/staff/head-office/product-lists";
    private const string RangesPath = "/api/v1/staff/head-office/ranges";
    private const string HeadOfficeOrdersPath = "/api/v1/staff/head-office/orders";
    private const string PermissionsPath = "/api/v1/staff/manager/restriction-permissions";
    private const string TerritoriesPath = "/api/v1/staff/manager/territories";
    private const string RepHomePath = "/api/v1/staff/rep/home";
    private const string RepLocationsPath = "/api/v1/staff/rep/locations";
    private const string RepProductsPath = "/api/v1/staff/rep/products";
    public const int DefaultOrdersPageLimit = 50;
    public const string NextCursorHeaderName = SalesApiSender.NextCursorHeaderName;

    private readonly SalesApiSender _sender = new(httpClient, logger);

    internal Task<ApiCallResult<string[]>> GetStaffRolesAsync(CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<string[]>(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/staff/access"), cancellationToken);

    internal Task<ApiCallResult<GeographyDto>> GetGeographyAsync(
        int? regionId, int? countyId, string? after, CancellationToken cancellationToken)
    {
        string path = QueryHelpers.AddQueryString(GeographyPath, new Dictionary<string, string?>
        {
            ["regionId"] = regionId?.ToString(CultureInfo.InvariantCulture),
            ["countyId"] = countyId?.ToString(CultureInfo.InvariantCulture),
            ["after"] = after
        });
        return _sender.SendForValueAsync<GeographyDto>(
            new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);
    }

    internal Task<ApiCallResult<PlaceDto>> AddPlaceAsync(
        string name, int? regionId, int? countyId, CancellationToken cancellationToken)
    {
        GeographyLevel level = GeographyLevel.Under(regionId, countyId)
            ?? throw new ArgumentException("A county needs its region.", nameof(countyId));
        return _sender.SendForValueAsync<PlaceDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{GeographyPath}/{level.RouteSegment}")
            {
                Content = JsonContent.Create(new { name, regionId, countyId })
            },
            cancellationToken);
    }

    internal Task<ApiCallResult<TownMatchesDto>> FindTownsAsync(string startsWith, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<TownMatchesDto>(
            new HttpRequestMessage(
                HttpMethod.Get, QueryHelpers.AddQueryString($"{GeographyPath}/towns", "startsWith", startsWith)),
            cancellationToken);

    internal Task<ApiCallResult<CustomerListDto>> GetCustomersAsync(
        string? after, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CustomerListDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                CustomersPath, new Dictionary<string, string?> { ["after"] = after })),
            cancellationToken);

    internal Task<ApiCallResult<CustomerDto>> AddCustomerAsync(string name, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CustomerDto>(
            new HttpRequestMessage(HttpMethod.Post, CustomersPath) { Content = JsonContent.Create(new { name }) },
            cancellationToken);

    internal Task<ApiCallResult<CustomerDetailsDto>> GetCustomerAsync(
        int customerId, int? afterLocationId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CustomerDetailsDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                CustomerPath(customerId),
                new Dictionary<string, string?>
                {
                    ["after"] = afterLocationId?.ToString(CultureInfo.InvariantCulture)
                })),
            cancellationToken);

    internal Task<ApiCallResult<LocationDto>> AddLocationAsync(
        int customerId, string name, int townId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<LocationDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{CustomerPath(customerId)}/locations")
            {
                Content = JsonContent.Create(new { name, townId })
            },
            cancellationToken);

    internal Task<ApiCallResult<LocationDetailsDto>> GetLocationAsync(
        int customerId, int locationId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<LocationDetailsDto>(
            new HttpRequestMessage(HttpMethod.Get, LocationPath(customerId, locationId)), cancellationToken);

    internal Task<ApiCallResult<ContactDto>> AddContactAsync(
        int customerId, int locationId, string name, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ContactDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{LocationPath(customerId, locationId)}/contacts")
            {
                Content = JsonContent.Create(new { name })
            },
            cancellationToken);

    internal Task<ApiCallResult<ContactDto>> LinkContactAsync(
        int customerId, int locationId, int contactId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ContactDto>(
            new HttpRequestMessage(HttpMethod.Put, string.Create(
                CultureInfo.InvariantCulture, $"{LocationPath(customerId, locationId)}/contacts/{contactId}")),
            cancellationToken);

    internal Task<ApiCallResult<ContactDto>> ReplaceMainContactAsync(
        int customerId, int locationId, int contactId, int replacesContactId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ContactDto>(
            new HttpRequestMessage(HttpMethod.Put, $"{LocationPath(customerId, locationId)}/main-contact")
            {
                Content = JsonContent.Create(new { contactId, replacesContactId })
            },
            cancellationToken);

    /// <summary>Reads a category, or the top of the tree when the id is null.</summary>
    internal Task<ApiCallResult<CategoryPageDto>> GetCategoryAsync(
        int? categoryId, string? afterSku, CancellationToken cancellationToken)
    {
        string path = categoryId is { } id ? CategoryPath(id) : CategoriesPath;
        return _sender.SendForValueAsync<CategoryPageDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                path, new Dictionary<string, string?> { ["after"] = afterSku })),
            cancellationToken);
    }

    internal Task<ApiCallResult<CatalogItemDto>> AddProductAsync(
        int categoryId, string sku, string name, decimal unitPrice, MeasureDto measure, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CatalogItemDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{CategoryPath(categoryId)}/products")
            {
                Content = JsonContent.Create(new
                {
                    sku, name, unitPrice, measure = new { measure.Unit, measure.Minimum, measure.Step }
                })
            },
            cancellationToken);

    /// <param name="limit">The most products to list, or null for the usual page.</param>
    internal Task<ApiCallResult<FoundProductsDto>> SearchProductsAsync(
        ProductSearchDto search, string? afterSku, int? limit, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<FoundProductsDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                ProductsPath,
                new Dictionary<string, string?>
                {
                    ["text"] = search.Text,
                    ["brandId"] = search.BrandId?.ToString(CultureInfo.InvariantCulture),
                    ["supplierId"] = search.SupplierId?.ToString(CultureInfo.InvariantCulture),
                    ["categoryId"] = search.CategoryId?.ToString(CultureInfo.InvariantCulture),
                    ["includeUnavailable"] = search.IncludeUnavailable ? "true" : "false",
                    ["notInRangeId"] = search.NotInRangeId?.ToString(CultureInfo.InvariantCulture),
                    ["after"] = afterSku,
                    ["limit"] = limit?.ToString(CultureInfo.InvariantCulture)
                })),
            cancellationToken);

    /// <summary>Lists the active Ranges.</summary>
    internal Task<ApiCallResult<RangeDto[]>> GetRangesAsync(CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RangeDto[]>(new HttpRequestMessage(HttpMethod.Get, RangesPath), cancellationToken);

    internal Task<ApiCallResult<RangeDetailsDto>> GetRangeAsync(
        int rangeId, string? afterSku, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RangeDetailsDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                RangePath(rangeId), new Dictionary<string, string?> { ["after"] = afterSku })),
            cancellationToken);

    internal Task<ApiCallResult<RangeDto>> CreateRangeAsync(
        string name, Guid[] productIds, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RangeDto>(
            new HttpRequestMessage(HttpMethod.Post, RangesPath) { Content = JsonContent.Create(new { name, productIds }) },
            cancellationToken);

    /// <summary>Creates an active Range with the products that another Range has.</summary>
    internal Task<ApiCallResult<RangeDto>> CopyRangeAsync(
        int rangeId, string name, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RangeDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{RangePath(rangeId)}/copies")
            {
                Content = JsonContent.Create(new { name })
            },
            cancellationToken);

    internal Task<ApiCallResult<AddedToRangeDto>> AddToRangeAsync(
        int rangeId, Guid[] productIds, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<AddedToRangeDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{RangePath(rangeId)}/products")
            {
                Content = JsonContent.Create(new { productIds })
            },
            cancellationToken);

    /// <summary>Reads what archiving a Range would do. Answers 409 when it is archived already.</summary>
    internal Task<ApiCallResult<RangeArchivePreviewDto>> PreviewRangeArchiveAsync(
        int rangeId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RangeArchivePreviewDto>(
            new HttpRequestMessage(HttpMethod.Get, $"{RangePath(rangeId)}/archive"), cancellationToken);

    /// <summary>Archives a Range, if that still affects as many products as the preview said. Otherwise answers 409.</summary>
    internal Task<ApiCallResult<RangeDto>> ArchiveRangeAsync(
        int rangeId, RangeArchiveImpactDto expected, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RangeDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{RangePath(rangeId)}/archive")
            {
                Content = JsonContent.Create(expected)
            },
            cancellationToken);

    /// <summary>Makes a Range active again. Answers 409 when another active Range has its name.</summary>
    internal Task<ApiCallResult<UnarchivedRangeDto>> UnarchiveRangeAsync(
        int rangeId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<UnarchivedRangeDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{RangePath(rangeId)}/unarchive"), cancellationToken);

    /// <summary>Takes a product out of a Range.</summary>
    /// <param name="allowUnavailable">
    ///     Whether the product may become unavailable. Without it, removing one from its last active Range answers 409.
    /// </param>
    internal Task<ApiCallResult<RemovedFromRangeDto>> RemoveFromRangeAsync(
        int rangeId, Guid productId, bool allowUnavailable, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RemovedFromRangeDto>(
            new HttpRequestMessage(
                HttpMethod.Delete,
                $"{RangePath(rangeId)}/products/{productId}?allowUnavailable={(allowUnavailable ? "true" : "false")}"),
            cancellationToken);

    internal Task<ApiCallResult<ProductDetailsDto>> GetProductAsync(
        Guid productId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ProductDetailsDto>(
            new HttpRequestMessage(HttpMethod.Get, $"{ProductsPath}/{productId}"), cancellationToken);

    internal Task<ApiCallResult<CatalogItemDto>> ChangeBasePriceAsync(
        Guid productId, decimal price, decimal replacesPrice, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CatalogItemDto>(
            new HttpRequestMessage(HttpMethod.Put, $"{ProductsPath}/{productId}/base-price")
            {
                Content = JsonContent.Create(new { price, replacesPrice })
            },
            cancellationToken);

    /// <summary>Gives a product a base price that starts on a later day.</summary>
    internal Task<ApiCallResult<ScheduledPriceDto>> SchedulePriceAsync(
        Guid productId, decimal price, DateOnly startsOn, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ScheduledPriceDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{ProductsPath}/{productId}/scheduled-prices")
            {
                Content = JsonContent.Create(new { price, startsOn })
            },
            cancellationToken);

    /// <summary>Cancels a price that has not started. One that has started or is gone is not found.</summary>
    internal Task<ApiCallResult<CancelledPriceDto>> CancelScheduledPriceAsync(
        Guid productId, DateOnly startsOn, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CancelledPriceDto>(
            new HttpRequestMessage(
                HttpMethod.Delete,
                string.Create(
                    CultureInfo.InvariantCulture, $"{ProductsPath}/{productId}/scheduled-prices/{startsOn:yyyy-MM-dd}")),
            cancellationToken);

    /// <summary>Changes how a product is sold. Orders already submitted keep their unit.</summary>
    internal Task<ApiCallResult<CatalogItemDto>> SetMeasureAsync(
        Guid productId, MeasureDto measure, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CatalogItemDto>(
            new HttpRequestMessage(HttpMethod.Put, $"{ProductsPath}/{productId}/measure")
            {
                Content = JsonContent.Create(new { measure.Unit, measure.Minimum, measure.Step })
            },
            cancellationToken);

    /// <summary>
    ///     Marks a product as Active, Discontinuing, RunOut or TemporarilyUnavailable. RunOut needs the quantity that is
    ///     left and its unit, and answers 412 when the product is sold in another one now. TemporarilyUnavailable can have
    ///     the day it is expected back.
    /// </summary>
    internal Task<ApiCallResult<MarkedProductDto>> MarkProductAsync(
        Guid productId,
        string markedAs,
        decimal? runOutQuantity,
        string unit,
        DateOnly? expectedBack,
        CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<MarkedProductDto>(
            new HttpRequestMessage(HttpMethod.Put, $"{ProductsPath}/{productId}/availability")
            {
                Content = JsonContent.Create(new { markedAs, runOutQuantity, unit, expectedBack })
            },
            cancellationToken);

    /// <summary>Puts a product in a restriction group, or in none when the group is null.</summary>
    internal Task<ApiCallResult<ProductRestrictionDto>> SetRestrictionGroupAsync(
        Guid productId, int? restrictionGroupId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ProductRestrictionDto>(
            new HttpRequestMessage(HttpMethod.Put, $"{ProductsPath}/{productId}/restriction-group")
            {
                Content = JsonContent.Create(new { restrictionGroupId })
            },
            cancellationToken);

    /// <summary>
    ///     Replaces a product's profile, attributes, brands and supplier. The answer is a conflict when one of them has
    ///     been archived or deleted.
    /// </summary>
    internal Task<ApiCallResult<ProductClassificationDto>> SetClassificationAsync(
        Guid productId, ProductClassificationDto classification, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ProductClassificationDto>(
            new HttpRequestMessage(HttpMethod.Put, $"{ProductsPath}/{productId}/classification")
            {
                Content = JsonContent.Create(classification)
            },
            cancellationToken);

    /// <param name="list">The list's name in the address: brands, suppliers, profiles or attributes.</param>
    internal Task<ApiCallResult<ProductListSummaryDto[]>> GetProductListAsync(
        string list, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ProductListSummaryDto[]>(
            new HttpRequestMessage(HttpMethod.Get, $"{ProductListsPath}/{list}"), cancellationToken);

    internal Task<ApiCallResult<ProductListSummaryDto>> AddToProductListAsync(
        string list, string name, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ProductListSummaryDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{ProductListsPath}/{list}") { Content = JsonContent.Create(new { name }) },
            cancellationToken);

    internal Task<ApiCallResult<ProductListSummaryDto>> SetListEntryArchivedAsync(
        string list, int entryId, bool isArchived, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ProductListSummaryDto>(
            new HttpRequestMessage(HttpMethod.Put, $"{ListEntryPath(list, entryId)}/archived")
            {
                Content = JsonContent.Create(new { isArchived })
            },
            cancellationToken);

    /// <summary>The answer is a conflict when a product has the entry.</summary>
    internal Task<ApiCallResult<ProductListSummaryDto>> DeleteListEntryAsync(
        string list, int entryId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ProductListSummaryDto>(
            new HttpRequestMessage(HttpMethod.Delete, ListEntryPath(list, entryId)), cancellationToken);

    internal Task<ApiCallResult<RestrictionGroupDto[]>> GetRestrictionGroupsAsync(CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RestrictionGroupDto[]>(
            new HttpRequestMessage(HttpMethod.Get, RestrictionGroupsPath), cancellationToken);

    internal Task<ApiCallResult<RestrictionGroupDto>> AddRestrictionGroupAsync(
        string name, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RestrictionGroupDto>(
            new HttpRequestMessage(HttpMethod.Post, RestrictionGroupsPath) { Content = JsonContent.Create(new { name }) },
            cancellationToken);

    internal Task<ApiCallResult<RestrictionGroupDto>> SetRestrictionGroupArchivedAsync(
        int groupId, bool isArchived, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RestrictionGroupDto>(
            new HttpRequestMessage(HttpMethod.Put, $"{RestrictionGroupPath(groupId)}/archived")
            {
                Content = JsonContent.Create(new { isArchived })
            },
            cancellationToken);

    internal Task<ApiCallResult<RestrictionGroupDto>> DeleteRestrictionGroupAsync(
        int groupId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RestrictionGroupDto>(
            new HttpRequestMessage(HttpMethod.Delete, RestrictionGroupPath(groupId)), cancellationToken);

    /// <summary>Lists the submitted orders in a state, the last submitted first.</summary>
    internal Task<ApiCallResult<HeadOfficeOrderListDto>> GetHeadOfficeOrdersAsync(
        string state, int? after, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<HeadOfficeOrderListDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                HeadOfficeOrdersPath,
                new Dictionary<string, string?>
                {
                    ["state"] = state,
                    ["after"] = after?.ToString(CultureInfo.InvariantCulture)
                })),
            cancellationToken);

    /// <summary>Reads a submitted order for Head Office. A draft is not found.</summary>
    internal Task<ApiCallResult<HeadOfficeOrderDetailsDto>> GetHeadOfficeOrderAsync(
        int orderId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<HeadOfficeOrderDetailsDto>(
            new HttpRequestMessage(
                HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"{HeadOfficeOrdersPath}/{orderId}")),
            cancellationToken);

    /// <summary>
    ///     Records what the warehouse sent of an accepted order. Sending the same submission id again records nothing
    ///     more.
    /// </summary>
    internal Task<ApiCallResult<RecordedDespatchDto>> RecordDespatchAsync(
        int orderId,
        Guid submissionId,
        int revision,
        DateOnly despatchedOn,
        IReadOnlyList<DespatchEntryDto> lines,
        CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RecordedDespatchDto>(
            new HttpRequestMessage(
                HttpMethod.Post,
                string.Create(CultureInfo.InvariantCulture, $"{HeadOfficeOrdersPath}/{orderId}/despatches"))
            {
                Content = JsonContent.Create(new { submissionId, revision, despatchedOn, lines })
            },
            cancellationToken);

    internal Task<ApiCallResult<RepPermissionsDto[]>> GetRepPermissionsAsync(CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RepPermissionsDto[]>(
            new HttpRequestMessage(HttpMethod.Get, PermissionsPath), cancellationToken);

    internal Task<ApiCallResult<RepPermissionDetailsDto>> GetRepPermissionsAsync(
        string repId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RepPermissionDetailsDto>(
            new HttpRequestMessage(HttpMethod.Get, RepPermissionsPath(repId)), cancellationToken);

    /// <summary>Grants a rep permission for a restriction group, or removes it.</summary>
    internal Task<ApiCallResult<PermissionChangeDto>> SetRepPermissionAsync(
        string repId, int groupId, bool isGranted, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<PermissionChangeDto>(
            new HttpRequestMessage(
                isGranted ? HttpMethod.Put : HttpMethod.Delete,
                string.Create(CultureInfo.InvariantCulture, $"{RepPermissionsPath(repId)}/{groupId}")),
            cancellationToken);

    internal Task<ApiCallResult<CategoryMatchesDto>> SearchCategoriesAsync(
        string name, CancellationToken cancellationToken, bool includeArchived = false) =>
        _sender.SendForValueAsync<CategoryMatchesDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                $"{CategoriesPath}/search",
                new Dictionary<string, string?>
                {
                    ["name"] = name, ["includeArchived"] = includeArchived ? "true" : null
                })),
            cancellationToken);

    internal Task<ApiCallResult<CategoryLinkDto>> AddCategoryAsync(
        string name, int? parentId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CategoryLinkDto>(
            new HttpRequestMessage(HttpMethod.Post, CategoriesPath)
            {
                Content = JsonContent.Create(new { name, parentId })
            },
            cancellationToken);

    internal Task<ApiCallResult<CategoryLinkDto>> RenameCategoryAsync(
        int categoryId, string name, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CategoryLinkDto>(
            new HttpRequestMessage(HttpMethod.Put, $"{CategoryPath(categoryId)}/name")
            {
                Content = JsonContent.Create(new { name })
            },
            cancellationToken);

    /// <summary>Reads what moving a category under a parent would do, or to the top of the tree when it is null.</summary>
    internal Task<ApiCallResult<CategoryMoveDto>> PreviewCategoryMoveAsync(
        int categoryId, int? parentId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CategoryMoveDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                $"{CategoryPath(categoryId)}/move",
                new Dictionary<string, string?> { ["parentId"] = parentId?.ToString(CultureInfo.InvariantCulture) })),
            cancellationToken);

    /// <summary>Moves a category if that still moves as many subcategories and products as the preview said.</summary>
    internal Task<ApiCallResult<CategoryMoveDto>> MoveCategoryAsync(
        int categoryId, int? parentId, int subcategories, int products, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CategoryMoveDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{CategoryPath(categoryId)}/move")
            {
                Content = JsonContent.Create(new { parentId, subcategories, products })
            },
            cancellationToken);

    /// <summary>Reads what archiving a category would do, with its products going to the destination if one is given.</summary>
    internal Task<ApiCallResult<CategoryArchiveDto>> PreviewCategoryArchiveAsync(
        int categoryId, int? destinationId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CategoryArchiveDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                $"{CategoryPath(categoryId)}/archive",
                new Dictionary<string, string?>
                {
                    ["destinationId"] = destinationId?.ToString(CultureInfo.InvariantCulture)
                })),
            cancellationToken);

    /// <summary>
    ///     Archives a category and everything beneath it, if that still affects as many subcategories and products as
    ///     the preview said.
    /// </summary>
    internal Task<ApiCallResult<CategoryArchiveDto>> ArchiveCategoryAsync(
        int categoryId, int? destinationId, int subcategories, int products, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CategoryArchiveDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{CategoryPath(categoryId)}/archive")
            {
                Content = JsonContent.Create(new { destinationId, subcategories, products })
            },
            cancellationToken);

    /// <summary>Makes a category active again. Refused while its parent is archived.</summary>
    internal Task<ApiCallResult<CategoryLinkDto>> UnarchiveCategoryAsync(
        int categoryId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CategoryLinkDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{CategoryPath(categoryId)}/unarchive"), cancellationToken);

    /// <summary>
    ///     Reads the products directly in a category that match a search, or all of them when there is none. A page
    ///     holds as many as can be moved at once.
    /// </summary>
    internal Task<ApiCallResult<CategoryProductsDto>> GetCategoryProductsAsync(
        int categoryId, string? search, string? afterSku, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<CategoryProductsDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                $"{CategoryPath(categoryId)}/products",
                new Dictionary<string, string?> { ["search"] = search, ["after"] = afterSku })),
            cancellationToken);

    /// <summary>Moves products that are directly in the category to another one.</summary>
    internal Task<ApiCallResult<MovedProductsDto>> MoveProductsAsync(
        int categoryId, int destinationId, Guid[] productIds, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<MovedProductsDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{CategoryPath(categoryId)}/products/move")
            {
                Content = JsonContent.Create(new { destinationId, productIds })
            },
            cancellationToken);

    /// <summary>Reads what the signed-in rep has recorded today.</summary>
    internal Task<ApiCallResult<RepDayDto>> GetRepDayAsync(CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RepDayDto>(
            new HttpRequestMessage(HttpMethod.Get, RepHomePath), cancellationToken);

    /// <summary>Searches the locations that the signed-in rep owns, or lists them all when there is no search.</summary>
    internal Task<ApiCallResult<RepLocationMatchesDto>> FindRepLocationsAsync(
        string? search, int? after, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RepLocationMatchesDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                RepLocationsPath,
                new Dictionary<string, string?>
                {
                    ["search"] = search,
                    ["after"] = after?.ToString(CultureInfo.InvariantCulture)
                })),
            cancellationToken);

    /// <summary>Reads a location that the signed-in rep owns or has owned.</summary>
    internal Task<ApiCallResult<RepLocationDto>> GetRepLocationAsync(
        int locationId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RepLocationDto>(
            new HttpRequestMessage(
                HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}")),
            cancellationToken);

    /// <summary>
    ///     Records a call at a location that the signed-in rep owns. Sending the same call again is safe: it is
    ///     recorded once.
    /// </summary>
    internal Task<ApiCallResult<SavedCallDto>> SaveCallAsync(
        int locationId, SaveCallDto call, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<SavedCallDto>(
            new HttpRequestMessage(
                HttpMethod.Post, string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/calls"))
            {
                Content = JsonContent.Create(call)
            },
            cancellationToken);

    /// <summary>Reads a call that the signed-in rep recorded, or anyone's at a location that is theirs now.</summary>
    internal Task<ApiCallResult<SavedCallRecordDto>> GetSavedCallAsync(
        int locationId, int callId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<SavedCallRecordDto>(
            new HttpRequestMessage(
                HttpMethod.Get,
                string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/calls/{callId}")),
            cancellationToken);

    /// <summary>
    ///     Corrects a call that the signed-in rep recorded. It can change and remove what is there, but not add to
    ///     it. Sending the same correction again is safe.
    /// </summary>
    internal Task<ApiCallResult<SavedCallDto>> CorrectCallAsync(
        int locationId, int callId, CorrectCallDto correction, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<SavedCallDto>(
            new HttpRequestMessage(
                HttpMethod.Put,
                string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/calls/{callId}"))
            {
                Content = JsonContent.Create(correction)
            },
            cancellationToken);

    /// <summary>
    ///     Reads a submitted order that the signed-in rep took, or anyone's at a location that is theirs now. A
    ///     draft is not found.
    /// </summary>
    internal Task<ApiCallResult<SavedOrderRecordDto>> GetSavedOrderAsync(
        int locationId, int orderId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<SavedOrderRecordDto>(
            new HttpRequestMessage(HttpMethod.Get, $"{RepOrderPath(locationId, orderId)}/details"), cancellationToken);

    /// <summary>Reads the signed-in rep's draft or pending order, or what a new order starts from when there is no order id.</summary>
    internal Task<ApiCallResult<DraftOrderDto>> GetDraftOrderAsync(
        int locationId, int? orderId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<DraftOrderDto>(
            new HttpRequestMessage(
                HttpMethod.Get, orderId is { } id ? RepOrderPath(locationId, id) : RepOrdersPath(locationId)),
            cancellationToken);

    /// <summary>Starts an order with its first product. Sending the same submission id again starts no other.</summary>
    internal Task<ApiCallResult<ChangedOrderDto>> StartOrderAsync(
        int locationId, Guid submissionId, OrderEntryDto line, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ChangedOrderDto>(
            new HttpRequestMessage(HttpMethod.Post, RepOrdersPath(locationId))
            {
                Content = JsonContent.Create(new { submissionId, line.ProductId, line.Quantity, line.Unit })
            },
            cancellationToken);

    /// <summary>Puts a product on an order, or changes how much of it is ordered.</summary>
    /// <param name="seenPrice">The price that the rep was shown, which a product new to a pending order needs.</param>
    internal Task<ApiCallResult<ChangedOrderDto>> SetOrderLineAsync(
        SeenOrder order, OrderEntryDto line, decimal? seenPrice, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ChangedOrderDto>(
            new HttpRequestMessage(
                HttpMethod.Put, $"{RepOrderPath(order.LocationId, order.OrderId)}/lines/{line.ProductId}")
            {
                Content = JsonContent.Create(new { line.Quantity, line.Unit, state = order.State, unitPrice = seenPrice })
            },
            cancellationToken);

    internal Task<ApiCallResult<ChangedOrderDto>> RemoveOrderLineAsync(
        SeenOrder order, Guid productId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ChangedOrderDto>(
            new HttpRequestMessage(
                HttpMethod.Delete,
                $"{RepOrderPath(order.LocationId, order.OrderId)}/lines/{productId}?state={order.State}"),
            cancellationToken);

    /// <summary>Cancels a pending order. Cancelling it again is safe.</summary>
    internal Task<ApiCallResult<ChangedOrderDto>> CancelOrderAsync(
        int locationId, int orderId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ChangedOrderDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{RepOrderPath(locationId, orderId)}/cancellation"),
            cancellationToken);

    /// <summary>Deletes a draft for good. One that is gone already is not found.</summary>
    internal Task<ApiCallResult<ChangedOrderDto>> DeleteOrderAsync(
        int locationId, int orderId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ChangedOrderDto>(
            new HttpRequestMessage(HttpMethod.Delete, RepOrderPath(locationId, orderId)), cancellationToken);

    /// <summary>Submits a draft if it is still what the rep reviewed. Submitting it again is safe.</summary>
    internal Task<ApiCallResult<ChangedOrderDto>> SubmitOrderAsync(
        int locationId, int orderId, IReadOnlyList<ReviewedLineDto> lines, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<ChangedOrderDto>(
            new HttpRequestMessage(HttpMethod.Post, $"{RepOrderPath(locationId, orderId)}/submission")
            {
                Content = JsonContent.Create(new { lines })
            },
            cancellationToken);

    /// <summary>Reads what to count at a location that the signed-in rep owns.</summary>
    internal Task<ApiCallResult<SuggestedStockDto>> GetSuggestedStockAsync(
        int locationId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<SuggestedStockDto>(
            new HttpRequestMessage(HttpMethod.Get, string.Create(
                CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/suggested-stock")),
            cancellationToken);

    /// <summary>Reads what a follow-up to a call starts from, at a location that the signed-in rep owns.</summary>
    internal Task<ApiCallResult<FollowUpStartDto>> GetFollowUpStartAsync(
        int locationId, int callId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<FollowUpStartDto>(
            new HttpRequestMessage(HttpMethod.Get, string.Create(
                CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/calls/{callId}/follow-up")),
            cancellationToken);

    /// <summary>
    ///     Finds the products that the signed-in rep may see, by name or code, by category and by Range together.
    ///     Without any of them it lists them all. The answer has every page up to the last one asked for.
    /// </summary>
    /// <param name="excludeUnavailable">Whether to leave out Unavailable products. Those that are coming back stay in.</param>
    internal Task<ApiCallResult<RepProductMatchesDto>> FindRepProductsAsync(
        string? search,
        int? categoryId,
        int? rangeId,
        int pages,
        CancellationToken cancellationToken,
        bool excludeUnavailable = false) =>
        _sender.SendForValueAsync<RepProductMatchesDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                RepProductsPath,
                new Dictionary<string, string?>
                {
                    ["search"] = search,
                    ["categoryId"] = categoryId?.ToString(CultureInfo.InvariantCulture),
                    ["rangeId"] = rangeId?.ToString(CultureInfo.InvariantCulture),
                    ["excludeUnavailable"] = excludeUnavailable ? "true" : "false",
                    ["pages"] = pages.ToString(CultureInfo.InvariantCulture)
                })),
            cancellationToken);

    /// <summary>Reads the categories that hold products the signed-in rep may see.</summary>
    internal Task<ApiCallResult<RepCategoryDto[]>> GetRepCategoriesAsync(CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RepCategoryDto[]>(
            new HttpRequestMessage(HttpMethod.Get, $"{RepProductsPath}/categories"), cancellationToken);

    /// <summary>Reads the active Ranges that hold products the signed-in rep may see.</summary>
    internal Task<ApiCallResult<RepRangeDto[]>> GetRepRangesAsync(CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RepRangeDto[]>(
            new HttpRequestMessage(HttpMethod.Get, $"{RepProductsPath}/ranges"), cancellationToken);

    /// <summary>Reads products by id. Any that the signed-in rep may not see now are missing from the answer.</summary>
    internal Task<ApiCallResult<RepProductDto[]>> GetRepProductsAsync(
        IEnumerable<Guid> productIds, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<RepProductDto[]>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                $"{RepProductsPath}/named",
                productIds.Select(id => KeyValuePair.Create("id", (string?)id.ToString())))),
            cancellationToken);

    /// <summary>Reads the regions, a region's counties or a county's towns, with who owns each.</summary>
    internal Task<ApiCallResult<TerritoryPageDto>> GetTerritoriesAsync(
        int? regionId, int? countyId, string? after, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<TerritoryPageDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                TerritoriesPath,
                new Dictionary<string, string?>
                {
                    ["regionId"] = regionId?.ToString(CultureInfo.InvariantCulture),
                    ["countyId"] = countyId?.ToString(CultureInfo.InvariantCulture),
                    ["after"] = after
                })),
            cancellationToken);

    /// <summary>Reads a town's locations, with who owns each.</summary>
    internal Task<ApiCallResult<TerritoryPageDto>> GetTownCoverageAsync(
        int townId, string? after, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<TerritoryPageDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                string.Create(CultureInfo.InvariantCulture, $"{TerritoriesPath}/towns/{townId}/locations"),
                new Dictionary<string, string?> { ["after"] = after })),
            cancellationToken);

    /// <summary>Reads a place with the current reps, and the impact of assigning one of them if chosen.</summary>
    internal Task<ApiCallResult<AssignmentFormDto>> GetAssignmentAsync(
        string level, int id, string? repId, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<AssignmentFormDto>(
            new HttpRequestMessage(HttpMethod.Get, QueryHelpers.AddQueryString(
                AssignmentPath(level, id), new Dictionary<string, string?> { ["repId"] = repId })),
            cancellationToken);

    /// <param name="moving">The moves that the manager was shown. Others are refused as a conflict.</param>
    internal Task<ApiCallResult<AssignedPlaceDto>> AssignTerritoryAsync(
        string level, int id, string repId, IReadOnlyList<ExpectedMoveDto> moving, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<AssignedPlaceDto>(
            new HttpRequestMessage(HttpMethod.Put, AssignmentPath(level, id))
            {
                Content = JsonContent.Create(new { repId, moving })
            },
            cancellationToken);

    private static string RepOrdersPath(int locationId) =>
        string.Create(CultureInfo.InvariantCulture, $"{RepLocationsPath}/{locationId}/orders");

    private static string RepOrderPath(int locationId, int orderId) =>
        string.Create(CultureInfo.InvariantCulture, $"{RepOrdersPath(locationId)}/{orderId}");

    private static string AssignmentPath(string level, int id) =>
        string.Create(CultureInfo.InvariantCulture, $"{TerritoriesPath}/{Uri.EscapeDataString(level)}/{id}/assignment");

    private static string CategoryPath(int categoryId) =>
        string.Create(CultureInfo.InvariantCulture, $"{CategoriesPath}/{categoryId}");

    private static string RestrictionGroupPath(int groupId) =>
        string.Create(CultureInfo.InvariantCulture, $"{RestrictionGroupsPath}/{groupId}");

    private static string RangePath(int rangeId) =>
        string.Create(CultureInfo.InvariantCulture, $"{RangesPath}/{rangeId}");

    private static string ListEntryPath(string list, int entryId) =>
        string.Create(CultureInfo.InvariantCulture, $"{ProductListsPath}/{list}/{entryId}");

    private static string RepPermissionsPath(string repId) => $"{PermissionsPath}/{Uri.EscapeDataString(repId)}";

    private static string CustomerPath(int customerId) =>
        string.Create(CultureInfo.InvariantCulture, $"{CustomersPath}/{customerId}");

    private static string LocationPath(int customerId, int locationId) =>
        string.Create(CultureInfo.InvariantCulture, $"{CustomerPath(customerId)}/locations/{locationId}");

    public Task<ApiCallResult<IReadOnlyList<OrderDto>>> GetOrdersAsync(CancellationToken cancellationToken) =>
        GetOrdersAsync(DefaultOrdersPageLimit, cursor: null, cancellationToken);

    public async Task<ApiCallResult<IReadOnlyList<OrderDto>>> GetOrdersAsync(
        int limit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        SalesApiSender.UnwrapItems(
            await GetOrdersPageAsync(limit, cursor, cancellationToken),
            static page => page.Items);

    public Task<ApiCallResult<OrderPageDto>> GetOrdersPageAsync(
        int limit = DefaultOrdersPageLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        _sender.GetCursorPageAsync<OrderDto, OrderPageDto>(
            "/api/v1/orders",
            "Orders API",
            limit,
            cursor,
            static (items, nextCursor) => new OrderPageDto(items, nextCursor),
            cancellationToken);

    public Task<ApiCallResult<OrderDto>> CreateOrderAsync(CreateOrderDto request, CancellationToken cancellationToken) =>
        _sender.SendForValueAsync<OrderDto>(
            new HttpRequestMessage(HttpMethod.Post, "/api/v1/orders") { Content = JsonContent.Create(request) },
            cancellationToken,
            static status => $"Could not place order (HTTP {(int)status}).",
            "Sales.Api returned an empty order response.");
}

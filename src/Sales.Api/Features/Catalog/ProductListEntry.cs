namespace Sales.Api.Features.Catalog;

/// <summary>The lists that Head Office keeps to describe products with.</summary>
internal enum ProductListKind
{
    Brands,
    Suppliers,
    Profiles,
    Attributes
}

/// <summary>
///     What the lists have in common. Each list has its own table, so a supplier's id is never taken for a brand's.
///     Products keep an archived entry that they have, but it can't be chosen for others.
/// </summary>
internal abstract class ProductListEntry
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string NormalizedName { get; init; }
    public bool IsArchived { get; init; }
}

internal sealed class Brand : ProductListEntry;

internal sealed class Supplier : ProductListEntry;

/// <summary>The kind of product that something is, such as "Sun care, seasonal". A product has at most one.</summary>
internal sealed class ProductProfile : ProductListEntry;

/// <summary>Something that is true of a product, such as "Fragrance free". A product can have any number.</summary>
internal sealed class ProductAttribute : ProductListEntry;

internal sealed class ProductAttributeLink
{
    public Guid ProductId { get; init; }
    public int AttributeId { get; init; }
}

/// <summary>A brand that a product also goes by, besides its primary one.</summary>
internal sealed class AlternativeBrand
{
    public Guid ProductId { get; init; }
    public int BrandId { get; init; }
}

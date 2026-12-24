namespace Sales.Api.Features.Catalog;

/// <summary>
///     A place for products in the category tree. It can hold products and other categories at once, to any
///     depth. A category without a parent is at the top.
/// </summary>
internal sealed class Category
{
    public int Id { get; init; }
    public int? ParentId { get; init; }
    public Category? Parent { get; init; }
    public required string Name { get; set; }
    public required string NormalizedName { get; set; }

    /// <summary>
    ///     An archived category takes no products or subcategories. It holds no products, and everything beneath it is
    ///     archived too.
    /// </summary>
    public bool IsArchived { get; set; }
}

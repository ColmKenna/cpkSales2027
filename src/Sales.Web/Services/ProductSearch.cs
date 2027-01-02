using System.Globalization;

namespace Sales.Web.Services;

/// <summary>What a list of products can be narrowed by, and what it is narrowed to.</summary>
public sealed record ProductFilters(
    string? Search, int? CategoryId, int? RangeId, RepCategoryDto[] Categories, RepRangeDto[] Ranges);

/// <summary>What the pages that search for products to order have in common.</summary>
internal static class ProductSearch
{
    /// <summary>Adds the search, and which page of its results is open, to the route values of a page.</summary>
    public static Dictionary<string, string> WithSearch(
        this Dictionary<string, string> values, string? search, int? categoryId, int? rangeId, string? cursor)
    {
        if (!string.IsNullOrWhiteSpace(search))
            values["search"] = search;
        if (categoryId is { } category)
            values["categoryId"] = category.ToString(CultureInfo.InvariantCulture);
        if (rangeId is { } range)
            values["rangeId"] = range.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(cursor))
            values["cursor"] = cursor;
        return values;
    }

    /// <summary>
    ///     Says what a list leaves out until the rep narrows it, or returns null when nothing is outside the rep's Ranges.
    /// </summary>
    public static string? DescribeLeftOut(RepRangeDto[] ranges, bool isNarrowed) =>
        !isNarrowed && ranges.Any(range => range.IsOutside)
            ? "These are the products in your Ranges and those in no Range. Search, or choose a category or Range, to find any other."
            : null;

    /// <summary>Says how many products a list has, or how many this page of it shows.</summary>
    public static string CountProducts(int count, string? next, bool hasCursor) =>
        hasCursor || next is not null ? $"Showing {count} products" : count == 1 ? "1 product" : $"{count} products";

    /// <summary>Says what the search found, apart from what is listed under the Agreed Ranges above it.</summary>
    public static string DescribeFound(
        RepProductMatchesDto found, string? cursor, string? search, bool hasAgreed, bool isNarrowed) =>
        found.Items.Length > 0 ? CountProducts(found.Items.Length, found.Next, cursor is not null)
        : hasAgreed ? isNarrowed ? "No other products match" : "There are no other products"
        : string.IsNullOrWhiteSpace(search) ? "There are no products here"
        : $"No products match '{search}'";
}

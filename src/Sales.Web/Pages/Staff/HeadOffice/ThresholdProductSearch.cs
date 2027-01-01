using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>What the partial that finds a product to set a Low Stock Threshold for shows.</summary>
/// <param name="Text">What was searched for, or null before that.</param>
/// <param name="Found">Null when nothing was searched for.</param>
/// <param name="ThresholdPage">The page that sets the threshold of one product.</param>
/// <param name="Route">What that page needs besides the product.</param>
public sealed record ThresholdProductSearch(
    string? Text, ProductMatchesDto? Found, string ThresholdPage, IReadOnlyDictionary<string, string> Route)
{
    private const int MaxFound = 20;

    /// <summary>
    ///     Finds products by the words in their names and codes. A product that nobody can order now may come back, and
    ///     is still counted in a Stock Check, so those are found too.
    /// </summary>
    internal static Task<ApiCallResult<FoundProductsDto>> FindAsync(
        HeadOfficeCatalogClient catalog, string text, CancellationToken cancellationToken) =>
        catalog.SearchProductsAsync(
            new ProductSearchDto(text, null, null, null, IncludeUnavailable: true), null, MaxFound, cancellationToken);
}

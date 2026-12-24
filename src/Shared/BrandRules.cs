namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for the brands of a product.</summary>
internal static class BrandRules
{
    /// <summary>Returns what is wrong with a choice of brands, or null when it can be saved.</summary>
    public static string? FindProblem(int? primaryBrandId, IReadOnlyCollection<int> alternativeBrandIds)
    {
        if (alternativeBrandIds.Count == 0)
            return null;
        if (primaryBrandId is not { } primary)
            return "Choose a primary brand before adding an alternative brand.";
        return alternativeBrandIds.Contains(primary)
            ? "The primary brand can't also be an alternative brand."
            : null;
    }
}

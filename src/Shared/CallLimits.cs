namespace Sales;

/// <summary>Limits that Sales.Api and Sales.Web share for what a rep records on a Call.</summary>
internal static class CallLimits
{
    public const int MaxPitchNotesLength = 2000;
    public const int MaxStockLines = 100;

    /// <summary>How many times a rep can ask for more of the products that a search or a category lists.</summary>
    public const int MaxProductPages = 50;
}

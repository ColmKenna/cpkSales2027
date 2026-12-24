namespace Sales;

/// <summary>Limits that Sales.Api and Sales.Web share for what a rep records on a Call.</summary>
internal static class CallLimits
{
    public const int MaxPitchNotesLength = 2000;
    public const int MaxStockLines = 100;
}

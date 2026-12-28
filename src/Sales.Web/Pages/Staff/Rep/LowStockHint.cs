using Sales.Web.Services;

namespace Sales.Web.Pages.Staff.Rep;

/// <summary>
///     What the page says beneath Low when a count is at or below the location's low-stock level. It only informs:
///     nothing ticks Low but the rep.
/// </summary>
/// <param name="CountId">The id of the box that the count is typed in.</param>
/// <param name="Count">The count as the page shows it first, or null when there is none that can be saved.</param>
public sealed record LowStockHint(string CountId, LowStockLevelDto Low, decimal? Count)
{
    public string Id => IdFor(CountId);
    public decimal Level => Low.Level;
    public string Unit => Low.Unit;
    public string Text => Low.HintText;
    public bool IsShown => Count <= Level;

    /// <summary>Returns null when no level applies, or when it is in another unit than the count.</summary>
    internal static LowStockHint? For(LowStockLevelDto? level, string countId, string? count, string unit) =>
        level?.Unit == unit ? new LowStockHint(countId, level, Units.ReadCount(count, unit)) : null;

    internal static string IdFor(string countId) => $"low-hint-{countId}";
}

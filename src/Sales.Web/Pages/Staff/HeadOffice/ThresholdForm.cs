namespace Sales.Web.Pages.Staff.HeadOffice;

/// <summary>What the forms that set a Low Stock Threshold have in common, for a Location Profile or one Location.</summary>
internal static class ThresholdForm
{
    public const string UnitChanged =
        "Someone else changed the unit of this product while you had the page open, so nothing was saved. " +
        "Enter the threshold in the unit shown now.";

    /// <summary>Reads what was typed, or returns null with what to enter instead.</summary>
    public static decimal? Read(string? text, string? unit, out string problem)
    {
        bool isEach = unit == Units.Each;
        problem = isEach
            ? $"Enter a whole number from 1 to {CallLimits.MaxOrderQuantity}."
            : $"Enter a number above zero and up to {CallLimits.MaxOrderQuantity}, such as 2.5.";
        return Units.Read(text) is { } threshold && LocationProfileRules.IsThreshold(threshold, isWhole: isEach)
            ? threshold
            : null;
    }
}

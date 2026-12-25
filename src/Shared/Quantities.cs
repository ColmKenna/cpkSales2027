namespace Sales;

/// <summary>The rules that Sales.Api and Sales.Web share for quantities, counts and what a quantity costs.</summary>
internal static class Quantities
{
    /// <summary>How many decimal places the database keeps. A thousandth of a kilogram is a gram.</summary>
    public const int MaxDecimals = 3;

    public const decimal Smallest = 0.001m;

    public static bool IsPrecise(decimal value) => decimal.Round(value, MaxDecimals) == value;

    /// <summary>Whether a value can be the minimum or the step of a product sold by measure.</summary>
    public static bool IsMinimumOrStep(decimal value) =>
        value is > 0m and <= CallLimits.MaxOrderQuantity && IsPrecise(value);

    /// <summary>Whether a quantity can be ordered: the minimum, or any number of whole steps above it.</summary>
    public static bool Fits(decimal quantity, decimal minimum, decimal step) =>
        quantity >= minimum && quantity <= CallLimits.MaxOrderQuantity && (quantity - minimum) % step == 0m;

    /// <summary>Whether a rep can record a count. A count never has to follow the product's minimum or step.</summary>
    public static bool IsCount(decimal count, bool isWhole) =>
        count is >= 0m and <= int.MaxValue && (isWhole ? decimal.IsInteger(count) : IsPrecise(count));

    /// <summary>The most of a product that can be put in run-out. It catches typing mistakes.</summary>
    public const int MaxRunOut = 9_999_999;

    /// <summary>Whether there can be this much left to sell of a product when its run-out begins.</summary>
    public static bool IsRunOut(decimal quantity, bool isWhole) =>
        quantity is > 0m and <= MaxRunOut && IsCount(quantity, isWhole);

    /// <summary>Whether a quantity break can start at this quantity. It need not follow the product's step.</summary>
    public static bool IsBreak(decimal quantity, bool isWhole) =>
        quantity is > 0m and <= CallLimits.MaxOrderQuantity && IsCount(quantity, isWhole);

    /// <summary>What a quantity costs, in whole cents, so that the lines of an order add up to its total.</summary>
    public static decimal Cost(decimal quantity, decimal unitPrice) =>
        decimal.Round(quantity * unitPrice, 2, MidpointRounding.AwayFromZero);
}

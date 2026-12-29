using System.Globalization;

namespace Sales;

/// <summary>What the pages call the units that the API names, and how they write quantities and prices in them.</summary>
internal static class Units
{
    public const string Each = "Each";
    private const string Kilogram = "Kilogram";
    private const string Litre = "Litre";
    private const string Metre = "Metre";

    /// <summary>Every unit that Head Office can choose, with what the list calls it.</summary>
    public static readonly (string Unit, string Text)[] All =
        [(Each, "Each"), (Kilogram, "Kilogram (kg)"), (Litre, "Litre"), (Metre, "Metre")];

    /// <summary>What follows a price, such as " per kg". Empty for a product that is sold as Each.</summary>
    public static string Per(string unit) => unit == Each ? string.Empty : $" per {NameOne(unit)}";

    /// <summary>A price in a list of products, such as "€4.80 per kg" or "€12.00".</summary>
    public static string PriceText(decimal price, string unit) => $"{price:C}{Per(unit)}";

    /// <summary>A price beside a quantity, such as "€4.80 per kg" or "€12.00 each".</summary>
    public static string RateText(decimal price, string unit) => unit == Each ? $"{price:C} each" : PriceText(price, unit);

    /// <summary>A quantity break, such as "10+ at €2.00" or "10+ kg at €4.00 per kg".</summary>
    public static string BreakText(decimal fromQuantity, decimal price, string unit) =>
        $"{BreakQuantityText(fromQuantity, unit)} at {PriceText(price, unit)}";

    /// <summary>Where a quantity break starts, such as "10+" or "10+ kg".</summary>
    public static string BreakQuantityText(decimal fromQuantity, string unit) =>
        $"{Format(fromQuantity)}+{(unit == Each ? string.Empty : $" {NameMany(unit)}")}";

    /// <summary>What to add to a label for a quantity, such as " (kg)". Empty for Each.</summary>
    public static string LabelSuffix(string unit) => unit == Each ? string.Empty : $" ({NameMany(unit)})";

    /// <summary>A quantity with its unit, such as "2.5 kg" or "3".</summary>
    public static string Describe(decimal quantity, string unit) => Format(quantity) + Suffix(quantity, unit);

    /// <summary>What <see cref="Describe" /> puts after the number, such as " kg". Empty for Each.</summary>
    public static string Suffix(decimal quantity, string unit) =>
        unit == Each ? string.Empty : $" {(quantity == 1m ? NameOne(unit) : NameMany(unit))}";

    /// <summary>A quantity without zeros at the end, and with a decimal point whatever the server's language is.</summary>
    public static string Format(decimal quantity) => quantity.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Reads what <see cref="Format" /> writes, or what somebody typed. Null when it is no such number.</summary>
    public static decimal? Read(string? text) =>
        decimal.TryParse(
            text,
            NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out decimal number) && Quantities.IsPrecise(number)
            ? number
            : null;

    /// <summary>Reads a count that can be recorded for a product in this unit, which is whole for Each.</summary>
    public static decimal? ReadCount(string? text, string unit) =>
        Read(text) is { } count && Quantities.IsCount(count, unit == Each) ? count : null;

    /// <summary>Says what a count that <see cref="ReadCount" /> does not accept should be.</summary>
    public static string DescribeCountProblem(string text, string unit) =>
        text.TrimStart().StartsWith('-') ? "Enter 0 or more"
        : unit == Each ? "Enter a whole number"
        : "Enter a number, such as 2.5";

    /// <summary>Which keyboard a phone shows for a quantity.</summary>
    public static string InputMode(string unit) => unit == Each ? "numeric" : "decimal";

    private static string NameOne(string unit) => unit switch
    {
        Kilogram => "kg",
        Litre => "litre",
        Metre => "metre",
        _ => throw new InvalidOperationException($"The unit {unit} is unknown.")
    };

    private static string NameMany(string unit) => unit == Kilogram ? "kg" : $"{NameOne(unit)}s";
}

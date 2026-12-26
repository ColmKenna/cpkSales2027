using System.Globalization;

namespace Sales.Web.Services;

/// <summary>A point on the map, in degrees.</summary>
public sealed record PositionDto(double Latitude, double Longitude)
{
    /// <summary>The way maps show and accept it, such as "52.93290, -6.22440". It is good to about a metre.</summary>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Latitude:F5}, {Longitude:F5}");

    /// <summary>Reads what a map shows, such as "52.9329, -6.2244". Returns null for anything else.</summary>
    public static PositionDto? Parse(string text)
    {
        string[] parts = text.Split(',');
        return parts.Length == 2 && ReadNumber(parts[0]) is { } latitude && ReadNumber(parts[1]) is { } longitude &&
            PositionRules.IsPosition(latitude, longitude)
                ? new PositionDto(latitude, longitude)
                : null;
    }

    /// <summary>Reads a number with a decimal point, whatever the server's language is.</summary>
    internal static double? ReadNumber(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : null;
}

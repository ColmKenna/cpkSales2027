using System.Globalization;
using System.Text.Json.Serialization;

namespace Sales;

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

/// <summary>What the rep's device read.</summary>
/// <param name="AccuracyMetres">How far out the device said that it could be.</param>
public sealed record ReadPositionDto(double Latitude, double Longitude, double AccuracyMetres)
{
    /// <summary>Such as "52.79410, -6.16490, to within about 12 m".</summary>
    [JsonIgnore]
    public string Text => string.Create(
        CultureInfo.InvariantCulture,
        $"{new PositionDto(Latitude, Longitude)}, to within about {Math.Max(1, Math.Ceiling(AccuracyMetres)):0} m");
}

/// <summary>A position that a rep took with their device at a location, or that Head Office entered from a map.</summary>
/// <param name="AccuracyMetres">How far out the device said that it could be. Null when Head Office entered it.</param>
/// <param name="RepName">Who took it, or null when the signed-in rep or Head Office did.</param>
public sealed record RepPositionDto(
    int Id, double Latitude, double Longitude, double? AccuracyMetres, string? RepName, DateTimeOffset CapturedAt)
{
    public string PrecisionText => AccuracyMetres is null ? "Entered from a map" : "Confirmed on site";

    /// <summary>Such as "3 Dec 2026, 09:15 by you".</summary>
    public string TakenText =>
        $"{CapturedAt.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture)} by {RepName ?? (AccuracyMetres is null ? "Head Office" : "you")}";

    /// <summary>Such as "52.93290, -6.22440, to within about 12 m".</summary>
    public string PlaceText => AccuracyMetres is { } metres
        ? new ReadPositionDto(Latitude, Longitude, metres).Text
        : new PositionDto(Latitude, Longitude).ToString();
}

/// <param name="Town">The town that it was measured from, or null for the position that the location has now.</param>
public sealed record FarReadingDto(double DistanceKm, string? Town)
{
    /// <summary>Such as "about 3.4 km from Rathdrum".</summary>
    public string DistanceText
    {
        get
        {
            // Rounded up, because what is just over the limit must not read as being on it.
            string distance = DistanceKm < 10
                ? (Math.Ceiling(DistanceKm * 10) / 10).ToString("0.#", CultureInfo.InvariantCulture)
                : DistanceKm.ToString("N0", CultureInfo.InvariantCulture);
            return $"about {distance} km from {Town ?? "the position saved for this Location"}";
        }
    }
}

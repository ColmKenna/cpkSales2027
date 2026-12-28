using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Sales;

/// <summary>
///     One visit that a rep plans and makes. The recurring visits of a location and those of its campaigns are one stop,
///     because one Call can complete them all. A one-off without a campaign is a stop of its own at the location, because
///     its Call completes nothing else. Pages bind it from a form as one value.
/// </summary>
/// <param name="OneOffId">The one-off, or null for the location's usual stop.</param>
public readonly record struct VisitStopDto(int LocationId, int? OneOffId = null)
{
    /// <summary>Such as "12" for a location's usual stop and "12-345" for a one-off there. Forms and element ids use it.</summary>
    public override string ToString() => OneOffId is { } oneOff
        ? string.Create(CultureInfo.InvariantCulture, $"{LocationId}-{oneOff}")
        : LocationId.ToString(CultureInfo.InvariantCulture);

    /// <summary>What tells the stops at one location apart, such as "Murphy's (one-off visit)".</summary>
    internal string Describe(string location) => OneOffId is null ? location : $"{location} (one-off visit)";

    public static bool TryParse([NotNullWhen(true)] string? value, IFormatProvider? provider, out VisitStopDto stop)
    {
        stop = default;
        string[] parts = value?.Split('-') ?? [];
        if (parts.Length is 0 or > 2 || !TryParseId(parts[0], out int locationId))
            return false;

        int oneOffId = 0;
        if (parts.Length == 2 && !TryParseId(parts[1], out oneOffId))
            return false;

        stop = new VisitStopDto(locationId, parts.Length == 2 ? oneOffId : null);
        return true;
    }

    private static bool TryParseId(string text, out int id) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id);
}

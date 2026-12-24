using System.Text.Json.Serialization;

namespace Sales;

/// <summary>
///     What a rep can be assigned to, from the broadest to the most specific. The assignment at the most
///     specific level decides who owns a location.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<CoverageLevel>))]
public enum CoverageLevel
{
    Region = 1,
    County,
    Town,
    Location
}

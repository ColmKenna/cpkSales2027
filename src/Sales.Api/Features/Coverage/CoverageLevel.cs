using System.Text.Json.Serialization;

namespace Sales.Api.Features.Coverage;

/// <summary>What a rep can be assigned to, from the broadest to the most specific.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CoverageLevel>))]
internal enum CoverageLevel
{
    Region = 1,
    County,
    Town,
    Location
}

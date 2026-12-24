using System.Text.Json.Serialization;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;

namespace Sales.Api.Features.Visits;

/// <summary>How a rep made contact with a location.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CallChannel>))]
internal enum CallChannel
{
    InPerson = 1,
    Phone
}

/// <summary>A recorded contact between a rep and a location. It stays the rep's when the location changes owner.</summary>
internal sealed class Call
{
    public int Id { get; init; }
    public required int LocationId { get; init; }
    public Location Location { get; init; } = null!;
    public required string RepId { get; init; }
    public Rep Rep { get; init; } = null!;
    public required CallChannel Channel { get; init; }
    public required DateTimeOffset CapturedAtUtc { get; init; }
}

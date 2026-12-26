using System.Text.Json.Serialization;

namespace Sales.Api.Features.Prospecting;

/// <summary>How open a prospect is to becoming a customer.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Susceptibility>))]
internal enum Susceptibility
{
    High = 1,
    Medium,
    Low
}

/// <summary>What a rep thought of a prospect at one time. The latest one is current, and the earlier ones stay as its history.</summary>
internal sealed class SusceptibilityRating
{
    public int Id { get; init; }
    public int ProspectId { get; init; }
    public required Susceptibility Susceptibility { get; init; }

    /// <summary>Why, in the rep's words, or null.</summary>
    public required string? Notes { get; init; }

    public required DateTimeOffset RatedAtUtc { get; init; }
}

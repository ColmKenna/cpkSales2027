using System.Text.Json;
using System.Text.Json.Serialization;

namespace IdentityServerProject.Services.Roles;

/// <summary>
///     Strongly typed domain identifier for an Identity role.
/// </summary>
[JsonConverter(typeof(RoleIdJsonConverter))]
public readonly record struct RoleId(string Value) : IComparable<RoleId>, IEquatable<RoleId>
{
    /// <summary>The trimmed value. Empty, never null, also for a default instance.</summary>
    public string Value { get => field ?? string.Empty; } = Value?.Trim() ?? string.Empty;

    public static readonly RoleId Empty = new(string.Empty);

    public bool IsEmpty => string.IsNullOrWhiteSpace(Value);

    public int CompareTo(RoleId other) => string.Compare(Value, other.Value, StringComparison.Ordinal);

    public static RoleId Create(string? value) => new(value ?? string.Empty);

    public static implicit operator string(RoleId id) => id.Value;

    public static explicit operator RoleId(string? value) => Create(value);

    public bool Equals(RoleId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override int GetHashCode() => Value.GetHashCode(StringComparison.Ordinal);

    public override string ToString() => Value;
}

public sealed class RoleIdJsonConverter : JsonConverter<RoleId>
{
    public override RoleId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.TokenType == JsonTokenType.String
            ? RoleId.Create(reader.GetString())
            : RoleId.Empty;
    }

    public override void Write(Utf8JsonWriter writer, RoleId value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}
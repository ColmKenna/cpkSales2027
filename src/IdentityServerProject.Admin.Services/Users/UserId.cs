using System.Text.Json;
using System.Text.Json.Serialization;

namespace IdentityServerProject.Services.Users;

/// <summary>
///     Strongly typed domain identifier for an Identity user subject.
/// </summary>
[JsonConverter(typeof(UserIdJsonConverter))]
public readonly record struct UserId(string Value) : IComparable<UserId>, IEquatable<UserId>
{
    /// <summary>The trimmed value. Empty, never null, also for a default instance.</summary>
    public string Value { get => field ?? string.Empty; } = Value?.Trim() ?? string.Empty;

    public static readonly UserId Empty = new(string.Empty);

    public bool IsEmpty => string.IsNullOrWhiteSpace(Value);

    public int CompareTo(UserId other) => string.Compare(Value, other.Value, StringComparison.Ordinal);

    public static UserId Create(string? value) => new(value ?? string.Empty);

    public static implicit operator string(UserId id) => id.Value;

    public static explicit operator UserId(string? value) => Create(value);

    public bool Equals(UserId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override int GetHashCode() => Value.GetHashCode(StringComparison.Ordinal);

    public override string ToString() => Value;
}

public sealed class UserIdJsonConverter : JsonConverter<UserId>
{
    public override UserId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.TokenType == JsonTokenType.String
            ? UserId.Create(reader.GetString())
            : UserId.Empty;
    }

    public override void Write(Utf8JsonWriter writer, UserId value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}
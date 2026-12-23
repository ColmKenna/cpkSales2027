using System.Text.Json;
using System.Text.Json.Serialization;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Services.Scopes;

/// <summary>
///     Strongly typed domain identifier for an OAuth/OIDC scope (API scope or Identity resource).
/// </summary>
[JsonConverter(typeof(ScopeNameJsonConverter))]
public readonly record struct ScopeName(string Value) : IComparable<ScopeName>, IEquatable<ScopeName>
{
    /// <summary>The trimmed value. Empty, never null, also for a default instance.</summary>
    public string Value { get => field ?? string.Empty; } = Value?.Trim() ?? string.Empty;

    public static readonly ScopeName Empty = new(string.Empty);

    public bool IsEmpty => string.IsNullOrWhiteSpace(Value);

    public bool IsValid => !IsEmpty && Value.Length <= ValidationConstants.MaxScopeNameLength &&
                           ScopeValidationHelper.IsValidScopeName(Value);

    public int CompareTo(ScopeName other) => string.Compare(Value, other.Value, StringComparison.Ordinal);

    public static ScopeName Create(string? value) => new(value ?? string.Empty);

    public static implicit operator string(ScopeName scope) => scope.Value;

    public static explicit operator ScopeName(string? value) => Create(value);

    public bool Equals(ScopeName other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override int GetHashCode() => Value.GetHashCode(StringComparison.Ordinal);

    public override string ToString() => Value;
}

public sealed class ScopeNameJsonConverter : JsonConverter<ScopeName>
{
    public override ScopeName Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.TokenType == JsonTokenType.String
            ? ScopeName.Create(reader.GetString())
            : ScopeName.Empty;
    }

    public override void Write(Utf8JsonWriter writer, ScopeName value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}
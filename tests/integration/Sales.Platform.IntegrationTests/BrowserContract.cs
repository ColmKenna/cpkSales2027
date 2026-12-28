using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sales.Platform.IntegrationTests;

/// <summary>
///     Compares a real reply with the TypeScript interface that the browser app reads it as. The browser
///     app's own tests use made-up replies, so they cannot notice when the two drift apart.
/// </summary>
internal static partial class BrowserContract
{
    [GeneratedRegex(@"(?<name>\w+): (?<type>[^;]+);")]
    private static partial Regex InterfaceFieldPattern();

    private static readonly string Source =
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "BrowserContract", "bffClient.ts"));

    public static void AssertMatches(string interfaceName, JsonElement reply)
    {
        Dictionary<string, string> expected = ReadInterface(interfaceName);
        Dictionary<string, JsonElement> actual = reply.EnumerateObject().ToDictionary(field => field.Name, field => field.Value);

        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), actual.Keys.Order(StringComparer.Ordinal));
        Assert.All(expected, field => Assert.True(
            IsOfType(actual[field.Key], field.Value),
            $"{interfaceName}.{field.Key} is declared as '{field.Value}' but the reply held {actual[field.Key].GetRawText()}."));
    }

    private static Dictionary<string, string> ReadInterface(string name)
    {
        Match body = Regex.Match(Source, $@"export interface {name} \{{(?<fields>[^}}]*)\}}");
        Assert.True(body.Success, $"bffClient.ts has no interface {name}.");

        MatchCollection fields = InterfaceFieldPattern().Matches(body.Groups["fields"].Value);
        Assert.NotEmpty(fields);
        return fields.ToDictionary(field => field.Groups["name"].Value, field => field.Groups["type"].Value);
    }

    private static bool MatchesInterface(string name, JsonElement value)
    {
        AssertMatches(name, value);
        return true;
    }

    private static bool IsOfType(JsonElement value, string type) =>
        type.Split('|', StringSplitOptions.TrimEntries).Any(option => option switch
        {
            "string" => value.ValueKind == JsonValueKind.String,
            "number" => value.ValueKind == JsonValueKind.Number,
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "null" => value.ValueKind == JsonValueKind.Null,
            "string[]" => value.ValueKind == JsonValueKind.Array &&
                          value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String),
            "UnitOfMeasure" or "Availability" => value.ValueKind == JsonValueKind.String &&
                                                 Regex.IsMatch(Source, $@"export type {option} = [^;]*'{Regex.Escape(value.GetString()!)}'"),
            "Measure" => MatchesInterface(option, value),
            _ => throw new InvalidOperationException($"Teach BrowserContract about the TypeScript type '{option}'.")
        });
}

namespace Sales.Api.Features;

/// <summary>The rules that names of places, customers, contacts, categories and restriction groups follow.</summary>
internal static class NameRules
{
    /// <summary>Trims the name. Returns the problem to send back when it is blank or too long.</summary>
    public static IResult? Validate(string? input, int maxLength, out string name)
    {
        name = input?.Trim() ?? string.Empty;
        return name.Length is 0 || name.Length > maxLength
            ? Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["Name"] = [$"Enter a name of up to {maxLength} characters."]
            })
            : null;
    }

    /// <summary>The form in which names are compared and sorted, so that letter case makes no difference.</summary>
    public static string Normalize(string name) => name.ToUpperInvariant();

    /// <summary>
    ///     The normalized words of a search. An apostrophe separates words, because phones type a curly one where
    ///     the saved name has a straight one.
    /// </summary>
    public static IEnumerable<string> SplitWords(string? search) =>
        Normalize(search ?? string.Empty)
            .Split([' ', '\t', '\u00A0', '\'', '\u2018', '\u2019'], StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal);
}

namespace Sales;

/// <summary>How a search is split into words, the same on the website and on a tablet without a connection.</summary>
internal static class SearchWords
{
    /// <summary>
    ///     The words of a search in the form in which names are compared, in upper case. An apostrophe separates words,
    ///     because phones type a curly one where the saved name has a straight one.
    /// </summary>
    public static IEnumerable<string> Split(string? search) =>
        (search ?? string.Empty).ToUpperInvariant()
            .Split([' ', '\t', '\u00A0', '\'', '\u2018', '\u2019'], StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal);
}

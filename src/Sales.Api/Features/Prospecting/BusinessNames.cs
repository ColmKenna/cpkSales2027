using System.Globalization;
using System.Text;

namespace Sales.Api.Features.Prospecting;

/// <summary>Tells whether two names in one town are likely to be the same business. A person decides.</summary>
internal static class BusinessNames
{
    private static readonly HashSet<string> Fillers = ["THE", "AND", "OF", "CO", "LTD", "LIMITED"];

    /// <summary>Words for what a shop is. Another shop in the town can have the same ones.</summary>
    private static readonly HashSet<string> Trades = ["PHARMACY", "SHOP", "STORE", "STORES"];

    /// <summary>Words for where a shop is, which other shops there can have too.</summary>
    private static readonly HashSet<string> Places =
    [
        "MAIN", "HIGH", "STREET", "ROAD", "SQUARE", "AVENUE", "LANE", "QUAY", "BRIDGE", "UPPER", "LOWER",
        "NORTH", "SOUTH", "EAST", "WEST", "SHOPPING", "RETAIL", "CENTRE", "PARK"
    ];

    /// <summary>
    ///     Compares the words that tell one business from another, such as "Murphy" in "Murphy's Pharmacy, Main Street".
    ///     All those of one name must be in the other, give or take a letter. Names without any must have the same words.
    /// </summary>
    /// <param name="town">The name of the town that both are in, which says nothing about which business it is.</param>
    public static bool AreAlike(string name, string other, string town)
    {
        HashSet<string> townWords = [.. Words(town)];
        string[] words = Without(name), others = Without(other);
        string[] telling = Telling(words), otherTelling = Telling(others);
        if (telling.Length == 0 || otherTelling.Length == 0)
            return words.Length > 0 && words.ToHashSet().SetEquals(others);

        (string[] fewer, string[] more) =
            telling.Length <= otherTelling.Length ? (telling, otherTelling) : (otherTelling, telling);
        return fewer.All(word => more.Any(candidate => IsClose(word, candidate)));

        string[] Without(string text) =>
            [.. Words(text).Where(word => !Fillers.Contains(word) && !townWords.Contains(word)).Distinct()];

        static string[] Telling(string[] all) =>
            [.. all.Where(word => !Trades.Contains(word) && !Places.Contains(word))];
    }

    /// <summary>Reads "O'Brien", "O Brien" and "Ó Briain's" as one word each, without accents.</summary>
    internal static List<string> Words(string text)
    {
        var letters = new StringBuilder(text.Length);
        foreach (char c in text.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c))
                letters.Append(char.ToUpperInvariant(c));
            else if (c is not ('\'' or '\u2018' or '\u2019' or '`' or '\u00B4') &&
                     CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                letters.Append(' ');
        }

        var words = new List<string>();
        string prefix = "";
        foreach (string word in letters.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (prefix.Length == 0 && word is "O" or "MC" or "MAC")
            {
                prefix = word;
                continue;
            }

            string whole = prefix + word;
            words.Add(whole switch
            {
                "CHEMIST" or "CHEMISTS" or "PHARMACIES" => "PHARMACY",
                "ST" => "STREET",
                "RD" => "ROAD",
                _ => whole
            });
            prefix = "";
        }

        if (prefix.Length > 0)
            words.Add(prefix);
        return words;
    }

    /// <summary>Allows for a possessive or plural s, and for one wrong letter after the first of a longer word.</summary>
    private static bool IsClose(string word, string other)
    {
        (word, other) = (word.TrimEnd('S'), other.TrimEnd('S'));
        if (word == other)
            return true;
        if (Math.Min(word.Length, other.Length) < 5 || Math.Abs(word.Length - other.Length) > 1 || word[0] != other[0])
            return false;

        int start = 0;
        while (start < word.Length && start < other.Length && word[start] == other[start])
            start++;

        // After the first difference, the rest is the same once one letter is changed, added or left out.
        ReadOnlySpan<char> rest = word.AsSpan(start), otherRest = other.AsSpan(start);
        return rest.Length == otherRest.Length ? rest[1..].SequenceEqual(otherRest[1..])
            : rest.Length > otherRest.Length ? rest[1..].SequenceEqual(otherRest)
            : rest.SequenceEqual(otherRest[1..]);
    }
}

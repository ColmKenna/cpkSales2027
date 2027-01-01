using System.Text.RegularExpressions;

namespace Sales.Api.Features.Prospecting;

/// <summary>Tells whether two addresses in one town are likely to be the same place. A person decides.</summary>
internal static partial class BusinessAddresses
{
    [GeneratedRegex(@"\b([A-Z]\d[\dW])\s?([A-Z\d]{4})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Eircode();

    /// <summary>What an address can add after its town, which every other one there could say too.</summary>
    private static readonly HashSet<string> Areas = ["CO", "COUNTY", "IRELAND"];

    /// <summary>
    ///     Two Eircodes decide by themselves, because each address has its own. Otherwise the addresses must have the same
    ///     words and a number, such as "12 Main St." and "12 Main Street, Arklow, Co. Wicklow". Many shops are just on
    ///     "Main Street".
    /// </summary>
    /// <param name="town">The name of the town that both are in. It tells nothing, and neither does its county.</param>
    public static bool AreAlike(string address, string other, string town, string county)
    {
        if (ReadEircode(address) is { } eircode && ReadEircode(other) is { } otherEircode)
            return eircode == otherEircode;

        HashSet<string> words = Words(address);
        return words.Any(word => char.IsDigit(word[0])) && words.SetEquals(Words(other));

        HashSet<string> Words(string text) =>
        [
            .. BusinessNames.Words(Eircode().Replace(text, " "))
                .Except(BusinessNames.Words(town))
                .Except(BusinessNames.Words(county))
                .Except(Areas)
        ];
    }

    private static string? ReadEircode(string address) =>
        Eircode().Match(address) is { Success: true } match
            ? (match.Groups[1].Value + match.Groups[2].Value).ToUpperInvariant()
            : null;
}

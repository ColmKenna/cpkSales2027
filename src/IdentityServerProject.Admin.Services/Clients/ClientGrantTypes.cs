using System.Globalization;

namespace IdentityServerProject.Services.Clients;

internal static class ClientGrantTypes
{
    /// <summary>Turns a grant type without a label of its own into words: "my_grant" becomes "My Grant".</summary>
    public static string Prettify(string grantType)
    {
        string[] words = grantType.Replace('_', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words.Select(w => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(w)));
    }
}

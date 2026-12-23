using System.Globalization;
using Duende.IdentityServer.Models;

namespace IdentityServerProject.Services.Clients;

internal static class ClientGrantTypes
{
    /// <summary>Names the kind of client after its main grant type, or says that it has none.</summary>
    public static string Describe(string? grantType) => grantType switch
    {
        null => "Unknown",
        GrantType.AuthorizationCode => "Authorization Code",
        GrantType.ClientCredentials => "Client Credentials",
        GrantType.Hybrid => "Hybrid",
        GrantType.Implicit => "Implicit",
        GrantType.DeviceFlow => "Device Flow",
        _ => Prettify(grantType)
    };

    /// <summary>Turns a grant type without a label of its own into words: "my_grant" becomes "My Grant".</summary>
    private static string Prettify(string grantType)
    {
        string[] words = grantType.Replace('_', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words.Select(w => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(w)));
    }
}

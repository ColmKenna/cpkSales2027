using Duende.IdentityServer.Models;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace IdentityServerProject.Services.Clients;

public sealed partial class ClientDetailsService
{
    private static bool IsInteractiveClient(Client entity)
    {
        var grantTypes = entity.AllowedGrantTypes.Select(g => g.GrantType).ToList();
        if (grantTypes.Count == 0)
            return true;

        return grantTypes.Any(g => g != GrantType.ClientCredentials);
    }

    private static (bool HasDrifted, string? DriftDetails) EvaluatePresetDrift(Client entity,
        List<string> currentGrantTypes)
    {
        string? preset = entity.Properties.FirstOrDefault(p => p.Key == ClientCreateService.PresetPropertyKey)?.Value;
        if (string.IsNullOrWhiteSpace(preset))
            return (false, null);

        (bool Pkce, bool Secret, string[] GrantTypes) expected = preset switch
        {
            ClientPresetIds.MachineToMachine => (false, true, [GrantType.ClientCredentials]),
            ClientPresetIds.SpaNoBff => (true, false, [GrantType.AuthorizationCode]),
            _ => (true, true, [GrantType.AuthorizationCode])
        };

        List<string> mismatches = [];
        if (entity.RequirePkce != expected.Pkce)
            mismatches.Add(
                $"PKCE is {(entity.RequirePkce ? "required" : "optional")}, preset '{preset}' expects {(expected.Pkce ? "required" : "optional")}");

        if (entity.RequireClientSecret != expected.Secret)
            mismatches.Add(
                $"Client secret is {(entity.RequireClientSecret ? "required" : "not required")}, preset '{preset}' expects {(expected.Secret ? "required" : "not required")}");

        var expectedSorted = expected.GrantTypes.Order(StringComparer.Ordinal).ToList();
        if (!currentGrantTypes.SequenceEqual(expectedSorted, StringComparer.Ordinal))
            mismatches.Add(
                $"Grant types are [{string.Join(", ", currentGrantTypes)}], preset '{preset}' expects [{string.Join(", ", expectedSorted)}]");

        return mismatches.Count > 0
            ? (true, string.Join("; ", mismatches))
            : (false, null);
    }
}

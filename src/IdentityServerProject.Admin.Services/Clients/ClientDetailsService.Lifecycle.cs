using System.Globalization;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace IdentityServerProject.Services.Clients;

public sealed partial class ClientDetailsService
{
    public async Task<ClientDetailsModel?> GetClientDetailsAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        ClientDetailsRow? client = await LoadClientDetailsRowAsync(clientId.Value, cancellationToken);
        return client is null ? null : MapToClientDetailsModel(client);
    }

    private Task<ClientDetailsRow?> LoadClientDetailsRowAsync(string clientId, CancellationToken cancellationToken) =>
        _configurationDbContext.Clients
            .AsNoTracking()
            .AsSplitQuery()
            .Where(c => c.ClientId == clientId)
            .Select(c => new ClientDetailsRow
            {
                ClientId = c.ClientId,
                ClientName = c.ClientName,
                Description = c.Description,
                Enabled = c.Enabled,
                RequirePkce = c.RequirePkce,
                RequireClientSecret = c.RequireClientSecret,
                RequireConsent = c.RequireConsent,
                AllowOfflineAccess = c.AllowOfflineAccess,
                AccessTokenLifetime = c.AccessTokenLifetime,
                RedirectUrisCount = c.RedirectUris.Count(),
                CorsOriginsCount = c.AllowedCorsOrigins.Count(),
                SecretsCount = c.ClientSecrets.Count(),
                AllowedScopesCount = c.AllowedScopes.Count(),
                DisabledAtValue = c.Properties
                    .Where(p => p.Key == DisabledAtPropertyKey)
                    .Select(p => p.Value)
                    .FirstOrDefault(),
                AllowedGrantTypes = c.AllowedGrantTypes
                    .OrderBy(g => g.Id)
                    .Select(g => g.GrantType)
                    .ToList(),
                AllowedScopes = c.AllowedScopes
                    .OrderBy(s => s.Id)
                    .Select(s => s.Scope)
                    .ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);

    private ClientDetailsModel MapToClientDetailsModel(ClientDetailsRow client)
    {
        string grantTypesString = client.AllowedGrantTypes.Count > 0
            ? string.Join(", ", client.AllowedGrantTypes)
            : "None";
        (bool canDelete, string? deleteBlockReason) =
            EvaluateDeleteEligibility(client.Enabled, client.DisabledAtValue, _timeProvider.GetUtcNow());

        return new ClientDetailsModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            Description = client.Description,
            ClientType = ClientGrantTypes.Describe(client.AllowedGrantTypes.FirstOrDefault()),
            Enabled = client.Enabled,
            RequirePkce = client.RequirePkce,
            RequireClientSecret = client.RequireClientSecret,
            RequireConsent = client.RequireConsent,
            AllowOfflineAccess = client.AllowOfflineAccess,
            AccessTokenLifetime = TokenLifetime.FromSeconds(client.AccessTokenLifetime),
            AllowedGrantTypes = grantTypesString,
            RedirectUrisCount = client.RedirectUrisCount,
            CorsOriginsCount = client.CorsOriginsCount,
            SecretsCount = client.SecretsCount,
            AllowedScopesCount = client.AllowedScopesCount,
            AllowedScopes = client.AllowedScopes,
            CanDelete = canDelete,
            DeleteBlockReason = deleteBlockReason
        };
    }

    private sealed class ClientDetailsRow
    {
        public required string ClientId { get; init; }
        public string? ClientName { get; init; }
        public string? Description { get; init; }
        public bool Enabled { get; init; }
        public bool RequirePkce { get; init; }
        public bool RequireClientSecret { get; init; }
        public bool RequireConsent { get; init; }
        public bool AllowOfflineAccess { get; init; }
        public int AccessTokenLifetime { get; init; }
        public int RedirectUrisCount { get; init; }
        public int CorsOriginsCount { get; init; }
        public int SecretsCount { get; init; }
        public int AllowedScopesCount { get; init; }
        public string? DisabledAtValue { get; init; }
        public List<string> AllowedGrantTypes { get; init; } = [];
        public List<string> AllowedScopes { get; init; } = [];
    }

    public Task<bool> ToggleClientStatusAsync(ClientId clientId, CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.SetEnabled,
            clientId.Value,
            clientId.Value,
            () => ToggleClientStatusCoreAsync(clientId.Value, cancellationToken),
            cancellationToken);

    private Task<bool> ToggleClientStatusCoreAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return Task.FromResult(false);

        DateTimeOffset now = _timeProvider.GetUtcNow();
        return ExecuteSerializableClientMutationAsync(
            AuditAction.SetEnabled,
            clientId,
            (setTargetName, ct) => TryToggleClientStatusAsync(clientId, now, setTargetName, ct),
            cancellationToken);
    }

    private async Task<TransactionOutcome<SerializableClientMutation<bool>>> TryToggleClientStatusAsync(
        string clientId,
        DateTimeOffset now,
        Action<string> setTargetName,
        CancellationToken cancellationToken)
    {
        Client? client = await _configurationDbContext.Clients
            .AsSplitQuery()
            .Include(c => c.Properties.Where(p => p.Key == DisabledAtPropertyKey))
            .Include(c => c.AllowedCorsOrigins)
            .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);
        if (client is null)
        {
            setTargetName(clientId);
            return TransactionOutcome.Rollback(SerializableClientMutation<bool>.Deny(
                false, clientId, AuditReasonCode.NotFound, $"Client '{clientId}' was not found."));
        }

        string targetName = client.ClientName ?? clientId;
        setTargetName(targetName);
        List<string> corsOrigins = client.AllowedCorsOrigins.Select(o => o.Origin).ToList();
        client.Enabled = !client.Enabled;

        ClientProperty? disabledAtProperty =
            client.Properties.FirstOrDefault(p => p.Key == DisabledAtPropertyKey);
        if (client.Enabled)
        {
            if (disabledAtProperty is not null) client.Properties.Remove(disabledAtProperty);
        }
        else if (disabledAtProperty is null)
            client.Properties.Add(new ClientProperty
            {
                Key = DisabledAtPropertyKey,
                Value = now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)
            });

        return TransactionOutcome.Commit(SerializableClientMutation<bool>.Commit(
            true, targetName, $"Client status changed to {(client.Enabled ? "Enabled" : "Disabled")}", corsOrigins));
    }

    public Task<ClientDeleteResult>
        DeleteClientAsync(ClientId clientId, CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.Delete,
            clientId.Value,
            clientId.Value,
            () => DeleteClientCoreAsync(clientId.Value, cancellationToken),
            cancellationToken);

    private Task<ClientDeleteResult> DeleteClientCoreAsync(string clientId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return _audit.AuditDeniedAsync(
                AuditAction.Delete, AuditReasonCode.NotFound, clientId, clientId,
                ClientNotFoundMessage,
                ClientDeleteResult.Failed(ClientNotFoundMessage, AuditReasonCode.NotFound, AdminMutationStatus.NotFound),
                cancellationToken);

        DateTimeOffset now = _timeProvider.GetUtcNow();
        return ExecuteSerializableClientMutationAsync(
            AuditAction.Delete,
            clientId,
            (setTargetName, ct) => TryDeleteClientAsync(clientId, now, setTargetName, ct),
            cancellationToken);
    }

    private async Task<TransactionOutcome<SerializableClientMutation<ClientDeleteResult>>> TryDeleteClientAsync(
        string clientId,
        DateTimeOffset now,
        Action<string> setTargetName,
        CancellationToken cancellationToken)
    {
        Client? client = await _configurationDbContext.Clients
            .AsSplitQuery()
            .Include(c => c.Properties.Where(p => p.Key == DisabledAtPropertyKey))
            .Include(c => c.AllowedCorsOrigins)
            .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);
        if (client is null)
        {
            setTargetName(clientId);
            return TransactionOutcome.Rollback(SerializableClientMutation<ClientDeleteResult>.Deny(
                ClientDeleteResult.Failed(ClientNotFoundMessage, AuditReasonCode.NotFound, AdminMutationStatus.NotFound),
                clientId, AuditReasonCode.NotFound, ClientNotFoundMessage));
        }

        string clientName = client.ClientName ?? client.ClientId;
        setTargetName(clientName);
        (bool canDelete, string? deleteBlockReason) = EvaluateDeleteEligibility(client, now);
        if (!canDelete)
        {
            AuditReasonCode reasonCode = client.Enabled
                ? AuditReasonCode.ClientEnabled
                : AuditReasonCode.RetentionPeriod;
            return TransactionOutcome.Rollback(SerializableClientMutation<ClientDeleteResult>.Deny(
                ClientDeleteResult.Failed(deleteBlockReason!, reasonCode), clientName, reasonCode, deleteBlockReason!));
        }

        List<string> corsOrigins = client.AllowedCorsOrigins.Select(o => o.Origin).ToList();
        _configurationDbContext.Clients.Remove(client);
        return TransactionOutcome.Commit(SerializableClientMutation<ClientDeleteResult>.Commit(
            ClientDeleteResult.Succeeded(), clientName, $"Deleted client '{clientName}'", corsOrigins));
    }
}

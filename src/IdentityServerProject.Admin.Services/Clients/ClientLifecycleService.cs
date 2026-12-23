using System.Globalization;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace IdentityServerProject.Services.Clients;

public sealed class ClientLifecycleService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    TimeProvider timeProvider,
    IConfigurationStoreCacheInvalidator cacheInvalidator) : IClientLifecycleService
{
    private const string ClientNotFoundMessage = ClientMutationRunner.ClientNotFoundMessage;

    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.Client);
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;
    private readonly ClientMutationRunner _mutations = new(configurationDbContext, auditWriter, cacheInvalidator);
    private readonly TimeProvider _timeProvider = timeProvider;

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
        return _mutations.ExecuteAsync(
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
            .Include(c => c.Properties.Where(p => p.Key == ClientDeletePolicy.DisabledAtPropertyKey))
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
            client.Properties.FirstOrDefault(p => p.Key == ClientDeletePolicy.DisabledAtPropertyKey);
        if (client.Enabled)
        {
            if (disabledAtProperty is not null) client.Properties.Remove(disabledAtProperty);
        }
        else if (disabledAtProperty is null)
            client.Properties.Add(new ClientProperty
            {
                Key = ClientDeletePolicy.DisabledAtPropertyKey,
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
        return _mutations.ExecuteAsync(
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
            .Include(c => c.Properties.Where(p => p.Key == ClientDeletePolicy.DisabledAtPropertyKey))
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
        (bool canDelete, string? deleteBlockReason) = ClientDeletePolicy.Evaluate(client, now);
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

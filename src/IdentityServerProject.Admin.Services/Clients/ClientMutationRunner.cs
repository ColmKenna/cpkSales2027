using Duende.IdentityServer.EntityFramework.DbContexts;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;

namespace IdentityServerProject.Services.Clients;

/// <summary>
///     Changes one client in a serializable transaction, then clears the cached copy and writes the audit entry.
/// </summary>
internal sealed class ClientMutationRunner(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    IConfigurationStoreCacheInvalidator cacheInvalidator)
{
    public const string ClientNotFoundMessage = "Client not found.";

    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.Client);

    public async Task<TResult> ExecuteAsync<TResult>(
        AuditAction action,
        string clientId,
        Func<Action<string>, CancellationToken, Task<TransactionOutcome<SerializableClientMutation<TResult>>>> mutateAsync,
        CancellationToken cancellationToken)
    {
        string targetName = clientId;
        try
        {
            SerializableClientMutation<TResult> attempt = await configurationDbContext.ExecuteSerializableAsync(
                ct => mutateAsync(name => targetName = name, ct),
                cancellationToken);

            targetName = attempt.TargetName;
            if (!attempt.Succeeded)
                return await _audit.AuditDeniedAsync(
                    action, attempt.DeniedReasonCode, clientId, targetName,
                    attempt.AuditDetails, attempt.Result, cancellationToken);

            await cacheInvalidator.InvalidateClientAsync(clientId, cancellationToken);
            if (attempt.CorsOriginsToInvalidate is { Count: > 0 } corsOrigins)
                await cacheInvalidator.InvalidateCorsOriginsAsync(corsOrigins, cancellationToken);

            await _audit.AuditSucceededAsync(
                action, clientId, targetName, attempt.AuditDetails,
                attempt.ChangedValues?.Old, attempt.ChangedValues?.New, cancellationToken);
            return attempt.Result;
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(action, clientId, targetName, ex, cancellationToken);
            throw;
        }
    }
}

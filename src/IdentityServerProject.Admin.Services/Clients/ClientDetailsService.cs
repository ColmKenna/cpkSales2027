using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Validation;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace IdentityServerProject.Services.Clients;

public sealed partial class ClientDetailsService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    IClientConfigurationValidator clientConfigurationValidator,
    TimeProvider timeProvider,
    IConfigurationStoreCacheInvalidator cacheInvalidator,
    BackChannelLogoutPolicy? backChannelLogoutPolicy = null)
    : IClientOverviewService,
        IClientAuthenticationService,
        IClientPermissionsService,
        IClientTokenSettingsService
{
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.Client);
    private readonly BackChannelLogoutPolicy _backChannelLogoutPolicy =
        backChannelLogoutPolicy ?? BackChannelLogoutPolicy.Strict;
    private readonly IClientConfigurationValidator _clientConfigurationValidator = clientConfigurationValidator;
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;
    private readonly ClientMutationRunner _mutations = new(configurationDbContext, auditWriter, cacheInvalidator);
    private readonly TimeProvider _timeProvider = timeProvider;

    private Task<Client?> LoadTrackedClientForAuthenticationUpdateAsync(
        string clientId,
        CancellationToken cancellationToken) =>
        _configurationDbContext.Clients
            .AsSplitQuery()
            .Include(client => client.AllowedGrantTypes)
            .Include(client => client.RedirectUris)
            .Include(client => client.PostLogoutRedirectUris)
            .Include(client => client.AllowedCorsOrigins)
            .Include(client => client.ClientSecrets)
            .FirstOrDefaultAsync(client => client.ClientId == clientId, cancellationToken);

    private Task<Client?> LoadTrackedClientForPermissionsUpdateAsync(
        string clientId,
        CancellationToken cancellationToken) =>
        _configurationDbContext.Clients
            .AsSplitQuery()
            .Include(client => client.AllowedGrantTypes)
            .Include(client => client.RedirectUris)
            .Include(client => client.ClientSecrets)
            .Include(client => client.AllowedScopes)
            .FirstOrDefaultAsync(client => client.ClientId == clientId, cancellationToken);

    private Task<Client?> LoadTrackedClientForScalarUpdateAsync(
        string clientId,
        CancellationToken cancellationToken) =>
        _configurationDbContext.Clients
            .AsSplitQuery()
            .Include(client => client.AllowedGrantTypes)
            .Include(client => client.RedirectUris)
            .Include(client => client.ClientSecrets)
            .FirstOrDefaultAsync(client => client.ClientId == clientId, cancellationToken);

    private async Task<string?> ValidateClientAsync(
        Duende.IdentityServer.Models.Client proposed,
        CancellationToken cancellationToken)
    {
        var validationContext = new ClientConfigurationValidationContext(proposed);
        await _clientConfigurationValidator.ValidateAsync(validationContext, cancellationToken);
        return validationContext.IsValid
            ? null
            : validationContext.ErrorMessage ?? "Invalid client configuration.";
    }

    private static TransactionOutcome<SerializableClientMutation<AdminMutationResult>> DenyMissingClient(
        string clientId)
    {
        var result = AdminMutationResult.NotFoundResult();
        return DenyMutation(result, clientId, AuditReasonCode.NotFound, result.ErrorMessage!);
    }

    private static TransactionOutcome<SerializableClientMutation<AdminMutationResult>> DenyInvalidClient(
        string field, string error, string targetName) =>
        DenyMutation(
            AdminMutationResult.ValidationFailure(field, error), targetName, AuditReasonCode.ValidationFailed, error);

    private static TransactionOutcome<SerializableClientMutation<AdminMutationResult>> DenyMutation(
        AdminMutationResult result, string targetName, AuditReasonCode reasonCode, string auditDetails) =>
        TransactionOutcome.Rollback(SerializableClientMutation<AdminMutationResult>.Deny(
            result, targetName, reasonCode, auditDetails));

    private static void ReplaceCollection<TValue, TEntity>(
        ICollection<TEntity> target,
        IEnumerable<TValue> values,
        Func<TValue, TEntity> create)
    {
        target.Clear();
        foreach (TValue value in values) target.Add(create(value));
    }
}
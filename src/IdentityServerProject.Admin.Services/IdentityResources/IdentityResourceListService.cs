using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Scopes;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.IdentityResources;

public sealed class IdentityResourceListService(
    ConfigurationDbContext configurationDbContext,
    IScopeUsageService scopeUsageService,
    IAuditWriter auditWriter,
    IConfigurationStoreCacheInvalidator cacheInvalidator) : IIdentityResourceListService
{
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.IdentityResource);
    private readonly IConfigurationStoreCacheInvalidator _cacheInvalidator = cacheInvalidator;
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;
    private readonly IScopeUsageService _scopeUsageService = scopeUsageService;

    public Task<ListResult<IdentityResourceListItem>> GetIdentityResourcesAsync(
        ListQuery query,
        CancellationToken cancellationToken = default)
    {
        var rows = _configurationDbContext.IdentityResources.AsNoTracking()
            .Select(r => new IdentityResourceListItem
            {
                Name = r.Name,
                DisplayName = r.DisplayName,
                Description = r.Description,
                Enabled = r.Enabled,
                Required = r.Required,
                Emphasize = r.Emphasize,
                ShowInDiscoveryDocument = r.ShowInDiscoveryDocument,
                UserClaimsCount = r.UserClaims.Count,
                NonEditable = r.NonEditable,
                ClientReferenceCount = 0
            });
        return ScopeResourceWorkflowHelper.ListAsync(rows, query, _scopeUsageService, cancellationToken);
    }

    public async Task<IdentityResourceDeleteResult> DeleteIdentityResourceAsync(string name,
        CancellationToken cancellationToken = default)
    {
        if (BuiltInIdentityResourcePolicy.IsProtectedName(name))
            return await _audit.AuditDeniedAsync(
                AuditAction.Delete,
                AuditReasonCode.ProtectedResource,
                name,
                name,
                $"'{name}' is a protected identity resource name.",
                IdentityResourceDeleteResult.Blocked,
                cancellationToken);

        return await ScopeResourceWorkflowHelper.DeleteScopedResourceAsync(
            _configurationDbContext,
            _scopeUsageService,
            _cacheInvalidator,
            _audit,
            name,
            new ScopedResourceDeleteBehavior<IdentityResource, IdentityResourceDeleteResult>(
                "Identity Resource",
                IdentityResourceDeleteResult.Deleted,
                IdentityResourceDeleteResult.NotFound,
                IdentityResourceDeleteResult.Blocked,
                ct => _configurationDbContext.IdentityResources
                    .Include(r => r.UserClaims)
                    .FirstOrDefaultAsync(r => r.Name == name, ct),
                resource => resource.DisplayName,
                resource => _configurationDbContext.IdentityResources.Remove(resource),
                resource => resource.NonEditable
                    ? (AuditReasonCode.ProtectedResource, $"Identity Resource '{name}' is not editable.")
                    : null),
            cancellationToken);
    }
}

using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Scopes;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.ApiScopes;

public sealed class ApiScopeListService(
    ConfigurationDbContext configurationDbContext,
    IScopeUsageService scopeUsageService,
    IAuditWriter auditWriter,
    IConfigurationStoreCacheInvalidator cacheInvalidator) : IApiScopeListService
{
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.ApiScope);
    private readonly IConfigurationStoreCacheInvalidator _cacheInvalidator = cacheInvalidator;
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;
    private readonly IScopeUsageService _scopeUsageService = scopeUsageService;

    public Task<ListResult<ApiScopeListItem>> GetApiScopesAsync(
        ListQuery query,
        CancellationToken cancellationToken = default)
    {
        var rows = _configurationDbContext.ApiScopes.AsNoTracking()
            .Select(s => new ApiScopeListItem
            {
                Name = s.Name,
                DisplayName = s.DisplayName,
                Enabled = s.Enabled,
                ClientReferenceCount = 0
            });
        return ScopeResourceWorkflowHelper.ListAsync(rows, query, _scopeUsageService, cancellationToken);
    }

    public Task<ApiScopeDeleteResult> DeleteApiScopeAsync(string name,
        CancellationToken cancellationToken = default) =>
        ScopeResourceWorkflowHelper.DeleteScopedResourceAsync(
            _configurationDbContext,
            _scopeUsageService,
            _cacheInvalidator,
            _audit,
            name,
            new ScopedResourceDeleteBehavior<ApiScope, ApiScopeDeleteResult>(
                "API Scope",
                ApiScopeDeleteResult.Deleted,
                ApiScopeDeleteResult.NotFound,
                ApiScopeDeleteResult.Blocked,
                ct => _configurationDbContext.ApiScopes
                    .FirstOrDefaultAsync(s => s.Name == name, ct),
                scope => scope.DisplayName,
                scope => _configurationDbContext.ApiScopes.Remove(scope)),
            cancellationToken);
}

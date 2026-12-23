using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.ApiScopes;

public sealed class ApiScopeEditorService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    IConfigurationStoreCacheInvalidator cacheInvalidator) : IApiScopeEditorService
{
    private const string ClaimTypeField = nameof(ClaimType);
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.ApiScope);
    private readonly IConfigurationStoreCacheInvalidator _cacheInvalidator = cacheInvalidator;
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;

    public async Task<ApiScopeEditorModel?> GetForEditAsync(ScopeName name,
        CancellationToken cancellationToken = default)
    {
        ApiScope? entity = await LoadScopeAsync(name.Value, cancellationToken);
        return entity is null ? null : MapToEditorModel(entity);
    }

    public Task<AdminMutationResult> CreateAsync(CreateApiScopeCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = command.Name.Value;
        return _audit.ExecuteAuditedAsync(
            AuditAction.Create,
            name,
            command.DisplayName ?? name,
            () => CreateCoreAsync(command, cancellationToken),
            cancellationToken);
    }

    private async Task<AdminMutationResult> CreateCoreAsync(
        CreateApiScopeCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = command.Name.Value;
        string targetName = command.DisplayName ?? name;

        if (await ScopeResourceWorkflowHelper.ValidateCreateNameAsync(
                _audit, name, targetName, "Scope", cancellationToken) is { } validationFailure)
            return validationFailure;

        if (await ScopeResourceWorkflowHelper.CheckCreateNameCollisionAsync(
                _audit, name, targetName,
                [
                    (_configurationDbContext.ApiScopes.Select(s => s.Name),
                        "A scope with this name already exists."),
                    (_configurationDbContext.IdentityResources.Select(r => r.Name),
                        "An identity resource with this name already exists.")
                ],
                cancellationToken) is { } collisionFailure)
            return collisionFailure;

        var newScope = new ApiScope
        {
            Name = name,
            DisplayName = command.DisplayName,
            Description = command.Description,
            Enabled = true
        };

        _configurationDbContext.ApiScopes.Add(newScope);
        await _configurationDbContext.SaveChangesAsync(cancellationToken);

        await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.Create, name, targetName,
            $"Created API Scope '{name}'", cancellationToken);

        return AdminMutationResult.Success();
    }

    public Task<bool> UpdateBasicsAsync(UpdateApiScopeBasicsCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = command.Name.Value;
        return _audit.ExecuteAuditedAsync(
            AuditAction.Update,
            name,
            command.DisplayName ?? name,
            () => UpdateBasicsCoreAsync(command, cancellationToken),
            cancellationToken);
    }

    private async Task<bool> UpdateBasicsCoreAsync(
        UpdateApiScopeBasicsCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = command.Name.Value;
        string targetName = command.DisplayName ?? name;

        ApiScope? entity = await _configurationDbContext.ApiScopes
            .FirstOrDefaultAsync(s => s.Name == name, cancellationToken);
        if (entity is null)
            return await HandleScopeNotFoundAsync(AuditAction.Update, name, cancellationToken);

        entity.DisplayName = command.DisplayName;
        entity.Description = command.Description;
        entity.Enabled = command.Enabled;
        entity.Required = command.Required;
        entity.Emphasize = command.Emphasize;
        entity.ShowInDiscoveryDocument = command.ShowInDiscoveryDocument;

        await _configurationDbContext.SaveChangesAsync(cancellationToken);

        await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.Update, name, targetName,
            $"Updated basic settings for API Scope '{name}'", cancellationToken);

        return true;
    }

    public Task<AdminMutationResult> AddClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.AddClaim,
            name.Value,
            name.Value,
            () => AddClaimCoreAsync(name.Value, claimType, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> AddClaimCoreAsync(string name, ClaimType claimType,
        CancellationToken cancellationToken = default)
    {
        if (!claimType.IsValid)
            return await _audit.AuditDeniedAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, name, name,
                ResourceClaimWorkflowHelper.InvalidClaimTypeMessage,
                AdminMutationResult.ValidationFailure(
                    ClaimTypeField, ResourceClaimWorkflowHelper.InvalidClaimTypeMessage),
                cancellationToken);

        return await ResourceClaimWorkflowHelper.AddClaimAsync(
            _configurationDbContext, _cacheInvalidator, _audit, name, claimType,
            CreateClaimBehavior(name, claimType), cancellationToken);
    }

    public Task<bool> RemoveClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.RemoveClaim,
            name.Value,
            name.Value,
            async () => (await ResourceClaimWorkflowHelper.RemoveClaimAsync(
                _configurationDbContext, _cacheInvalidator, _audit, name.Value, claimType,
                CreateClaimBehavior(name.Value, claimType), cancellationToken)).Succeeded,
            cancellationToken);

    private ResourceClaimBehavior<ApiScope, ApiScopeClaim, AdminMutationResult> CreateClaimBehavior(
        string name, ClaimType claimType) =>
        new(
            "API Scope",
            $"API Scope '{name}'",
            AdminMutationResult.Success(),
            AdminMutationResult.NotFoundResult(),
            message => AdminMutationResult.ConflictResult(ClaimTypeField, message),
            ct => LoadTrackedScopeAsync(name, ct),
            scope => scope.UserClaims,
            _ => $"API Scope '{name}' or claim '{claimType}' was not found.");

    private Task<ApiScope?> LoadScopeAsync(string name, CancellationToken cancellationToken) =>
        _configurationDbContext.ApiScopes
            .AsNoTracking()
            .Include(s => s.UserClaims)
            .FirstOrDefaultAsync(s => s.Name == name, cancellationToken);

    private Task<ApiScope?> LoadTrackedScopeAsync(string name, CancellationToken cancellationToken) =>
        _configurationDbContext.ApiScopes
            .Include(s => s.UserClaims)
            .FirstOrDefaultAsync(s => s.Name == name, cancellationToken);

    private static ApiScopeEditorModel MapToEditorModel(ApiScope entity)
    {
        return new ApiScopeEditorModel
        {
            Name = entity.Name,
            DisplayName = entity.DisplayName,
            Description = entity.Description,
            Enabled = entity.Enabled,
            Required = entity.Required,
            Emphasize = entity.Emphasize,
            ShowInDiscoveryDocument = entity.ShowInDiscoveryDocument,
            Claims = entity.UserClaims.Select(c => c.Type).Order().ToList()
        };
    }

    private Task<bool> HandleScopeNotFoundAsync(AuditAction action, string name,
        CancellationToken cancellationToken) =>
        _audit.AuditDeniedAsync(action, AuditReasonCode.NotFound, name, name,
            $"API Scope '{name}' was not found.", false, cancellationToken);
}
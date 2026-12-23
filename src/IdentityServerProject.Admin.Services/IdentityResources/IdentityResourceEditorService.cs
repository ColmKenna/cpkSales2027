using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.IdentityResources;

public sealed class IdentityResourceEditorService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    IConfigurationStoreCacheInvalidator cacheInvalidator) : IIdentityResourceEditorService
{
    private const string OpenIdClaimType = "openid";

    private const string OpenIdClaimAddMessage =
        $"The '{OpenIdClaimType}' claim is protected and cannot be added. It is a scope, not a user claim.";

    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.IdentityResource);
    private readonly IConfigurationStoreCacheInvalidator _cacheInvalidator = cacheInvalidator;
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;

    public async Task<IdentityResourceEditorModel?> GetForEditAsync(ScopeName name,
        CancellationToken cancellationToken = default)
    {
        IdentityResource? entity = await LoadIdentityResourceAsync(name.Value, cancellationToken);
        return entity is null ? null : MapToEditorModel(entity);
    }

    public Task<AdminMutationResult> CreateAsync(CreateIdentityResourceCommand command,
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
        CreateIdentityResourceCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = command.Name.Value;
        string targetName = command.DisplayName ?? name;

        if (await ScopeResourceWorkflowHelper.ValidateCreateNameAsync(
                _audit, name, targetName, "Resource", cancellationToken) is { } validationFailure)
            return validationFailure;

        if (BuiltInIdentityResourcePolicy.IsProtectedName(name))
        {
            string message = $"'{name.Trim()}' is a protected identity resource name and cannot be created here.";
            return await _audit.AuditDeniedAsync(AuditAction.Create, AuditReasonCode.ProtectedResource, name, targetName,
                message, AdminMutationResult.DeniedResult(string.Empty, message), cancellationToken);
        }

        if (await ScopeResourceWorkflowHelper.CheckCreateNameCollisionAsync(
                _audit, name, targetName,
                [
                    (_configurationDbContext.IdentityResources.Select(r => r.Name),
                        "An identity resource with this name already exists."),
                    (_configurationDbContext.ApiScopes.Select(s => s.Name),
                        "An API scope with this name already exists.")
                ],
                cancellationToken) is { } collisionFailure)
            return collisionFailure;

        List<string> claimTypes = NormalizeClaimTypes(command.UserClaims);
        if (FindClaimTypeError(claimTypes) is { } claimError)
            return await _audit.AuditDeniedAsync(
                AuditAction.Create, AuditReasonCode.ValidationFailed, name, targetName, claimError,
                AdminMutationResult.ValidationFailure(nameof(command.UserClaims), claimError), cancellationToken);

        var newResource = new IdentityResource
        {
            Name = name,
            DisplayName = command.DisplayName,
            Description = command.Description,
            Enabled = command.Enabled,
            Required = command.Required,
            Emphasize = command.Emphasize,
            ShowInDiscoveryDocument = command.ShowInDiscoveryDocument,
            UserClaims = claimTypes.Select(type => new IdentityResourceClaim { Type = type }).ToList()
        };

        _configurationDbContext.IdentityResources.Add(newResource);
        await _configurationDbContext.SaveChangesAsync(cancellationToken);

        await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.Create, name, targetName,
            $"Created Identity Resource '{name}'", cancellationToken);

        return AdminMutationResult.Success();
    }

    private static List<string> NormalizeClaimTypes(IEnumerable<string>? claimTypes) =>
        (claimTypes ?? [])
        .Select(type => ClaimType.Create(type).Value)
        .Distinct(StringComparer.Ordinal)
        .ToList();

    private static string? FindClaimTypeError(List<string> claimTypes)
    {
        if (claimTypes.Any(type => !ClaimType.Create(type).IsValid))
            return ResourceClaimWorkflowHelper.InvalidClaimTypeMessage;
        if (claimTypes.Any(type => IsOpenIdClaim(ClaimType.Create(type))))
            return OpenIdClaimAddMessage;

        // The unique index may ignore letter case and would then refuse the whole resource.
        return claimTypes.Distinct(StringComparer.OrdinalIgnoreCase).Count() < claimTypes.Count
            ? "Claim types must not differ only in letter case."
            : null;
    }

    public Task<IdentityResourceEditResult> UpdateBasicsAsync(UpdateIdentityResourceBasicsCommand command,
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

    private async Task<IdentityResourceEditResult> UpdateBasicsCoreAsync(
        UpdateIdentityResourceBasicsCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = command.Name.Value;
        string targetName = command.DisplayName ?? name;

        IdentityResource? entity = await _configurationDbContext.IdentityResources
            .FirstOrDefaultAsync(r => r.Name == name, cancellationToken);

        if (entity is null)
            return await _audit.AuditDeniedAsync(AuditAction.Update, AuditReasonCode.NotFound, name, name,
                $"Identity Resource '{name}' was not found.", IdentityResourceEditResult.NotFound, cancellationToken);

        if (BuiltInIdentityResourcePolicy.IsProtected(entity))
        {
            string message = BuiltInIdentityResourcePolicy.ProtectedMessage(entity.Name);
            return await _audit.AuditDeniedAsync(AuditAction.Update, AuditReasonCode.ProtectedResource, name, targetName,
                message, IdentityResourceEditResult.Protected(message), cancellationToken);
        }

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
            $"Updated basic settings for Identity Resource '{name}'", cancellationToken);

        return IdentityResourceEditResult.Succeeded;
    }

    public Task<IdentityResourceEditResult> AddClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.AddClaim,
            name.Value,
            name.Value,
            () => AddClaimCoreAsync(name.Value, claimType, cancellationToken),
            cancellationToken);

    private async Task<IdentityResourceEditResult> AddClaimCoreAsync(string name, ClaimType claimType,
        CancellationToken cancellationToken = default)
    {
        if (!claimType.IsValid)
            return await _audit.AuditDeniedAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, name, name,
                ResourceClaimWorkflowHelper.InvalidClaimTypeMessage,
                IdentityResourceEditResult.InvalidClaimType(ResourceClaimWorkflowHelper.InvalidClaimTypeMessage),
                cancellationToken);

        // "openid" is a scope, never a user claim. Rejecting it on any resource predates the
        // resource-identity guard below and is kept because it is still correct — the two rules
        // are independent, and this one catches a nonsense edit the other has no opinion on.
        if (IsOpenIdClaim(claimType))
            return await DenyOpenIdClaimAsync(AuditAction.AddClaim, name, OpenIdClaimAddMessage, cancellationToken);

        return await ResourceClaimWorkflowHelper.AddClaimAsync(
            _configurationDbContext, _cacheInvalidator, _audit, name, claimType,
            CreateClaimBehavior(name, claimType), cancellationToken);
    }

    public Task<IdentityResourceEditResult> RemoveClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.RemoveClaim,
            name.Value,
            name.Value,
            () => RemoveClaimCoreAsync(name.Value, claimType, cancellationToken),
            cancellationToken);

    private async Task<IdentityResourceEditResult> RemoveClaimCoreAsync(string name, ClaimType claimType,
        CancellationToken cancellationToken = default)
    {
        if (IsOpenIdClaim(claimType))
            return await DenyOpenIdClaimAsync(AuditAction.RemoveClaim, name,
                $"The '{OpenIdClaimType}' claim is protected and cannot be removed.", cancellationToken);

        return await ResourceClaimWorkflowHelper.RemoveClaimAsync(
            _configurationDbContext, _cacheInvalidator, _audit, name, claimType,
            CreateClaimBehavior(name, claimType), cancellationToken);
    }

    private static bool IsOpenIdClaim(ClaimType claimType) =>
        string.Equals(claimType.Value, OpenIdClaimType, StringComparison.OrdinalIgnoreCase);

    private Task<IdentityResourceEditResult> DenyOpenIdClaimAsync(
        AuditAction action, string name, string message, CancellationToken cancellationToken) =>
        _audit.AuditDeniedAsync(action, AuditReasonCode.ProtectedResource, name, name, message,
            IdentityResourceEditResult.Protected(message), cancellationToken);

    private ResourceClaimBehavior<IdentityResource, IdentityResourceClaim, IdentityResourceEditResult>
        CreateClaimBehavior(string name, ClaimType claimType) =>
        new(
            "Identity Resource",
            "Identity Resource",
            IdentityResourceEditResult.Succeeded,
            IdentityResourceEditResult.NotFound,
            IdentityResourceEditResult.InvalidClaimType,
            ct => LoadTrackedIdentityResourceAsync(name, ct),
            resource => resource.UserClaims,
            resource => resource is null
                ? $"Identity Resource '{name}' was not found."
                : $"Claim '{claimType}' was not found on Identity Resource '{name}'.",
            (action, resource) => GetProtectionMessage(action, resource, claimType) is { } message
                ? (message, IdentityResourceEditResult.Protected(message))
                : null);

    private static string? GetProtectionMessage(AuditAction action, IdentityResource resource, ClaimType claimType)
    {
        // Checked ahead of the resource-level guard so the operator gets the specific reason
        // ("openid needs sub") rather than the general one, and so the invariant still holds if a
        // deployment ever clears the protection flag on a resource that has one.
        if (action == AuditAction.RemoveClaim &&
            BuiltInIdentityResourcePolicy.IsInvariantClaim(resource.Name, claimType))
            return BuiltInIdentityResourcePolicy.InvariantClaimMessage(resource.Name, claimType);

        return BuiltInIdentityResourcePolicy.IsProtected(resource)
            ? BuiltInIdentityResourcePolicy.ProtectedMessage(resource.Name)
            : null;
    }

    private Task<IdentityResource?> LoadIdentityResourceAsync(string name, CancellationToken cancellationToken) =>
        _configurationDbContext.IdentityResources
            .AsNoTracking()
            .Include(r => r.UserClaims)
            .FirstOrDefaultAsync(r => r.Name == name, cancellationToken);

    private Task<IdentityResource?> LoadTrackedIdentityResourceAsync(
        string name,
        CancellationToken cancellationToken) =>
        _configurationDbContext.IdentityResources
            .Include(r => r.UserClaims)
            .FirstOrDefaultAsync(r => r.Name == name, cancellationToken);

    private static IdentityResourceEditorModel MapToEditorModel(IdentityResource entity)
    {
        return new IdentityResourceEditorModel
        {
            Name = entity.Name,
            DisplayName = entity.DisplayName,
            Description = entity.Description,
            Enabled = entity.Enabled,
            Required = entity.Required,
            Emphasize = entity.Emphasize,
            ShowInDiscoveryDocument = entity.ShowInDiscoveryDocument,
            UserClaims = entity.UserClaims.Select(c => c.Type).Order().ToList(),
            IsProtected = BuiltInIdentityResourcePolicy.IsProtected(entity)
        };
    }
}
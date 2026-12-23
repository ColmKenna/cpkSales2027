using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Services.Apis;

public sealed partial class ApiResourceEditorService
{
    public Task<AdminMutationResult> AddClaimAsync(AddApiResourceClaimCommand command,
        CancellationToken cancellationToken = default)
    {
        string resourceName = TrimOrEmpty(command?.ResourceName.Value);
        return _audit.ExecuteAuditedAsync(
            AuditAction.AddClaim,
            resourceName,
            resourceName,
            () => AddClaimCoreAsync(command!, cancellationToken),
            cancellationToken);
    }

    private async Task<AdminMutationResult> AddClaimCoreAsync(AddApiResourceClaimCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = command.ResourceName.Value?.Trim() ?? string.Empty;
        var claimType = ClaimType.Create(command.ClaimType.Value);

        var errors = new ValidationErrorDictionary();
        AddIdentifierError(errors, "Name", "API Resource", name);
        if (claimType.IsEmpty)
            errors.AddError(nameof(AddApiResourceClaimCommand.ClaimType), "Claim type is required.");
        else if (claimType.Value.Length > ValidationConstants.MaxClaimTypeLength)
            errors.AddError(nameof(AddApiResourceClaimCommand.ClaimType),
                $"Claim type cannot exceed {ValidationConstants.MaxClaimTypeLength} characters.");
        if (errors.HasErrors)
            return await _audit.AuditDeniedAsync(
                AuditAction.AddClaim, AuditReasonCode.ValidationFailed, name, name,
                "API Resource claim validation failed.",
                AdminMutationResult.ValidationFailure(errors),
                cancellationToken);

        return await ResourceClaimWorkflowHelper.AddClaimAsync(
            _configurationDbContext, _cacheInvalidator, _audit, name, claimType,
            CreateClaimBehavior(name, claimType), cancellationToken);
    }

    public Task<AdminMutationResult> RemoveClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default)
    {
        string resourceName = TrimOrEmpty(name.Value);
        var claim = ClaimType.Create(claimType.Value);
        return _audit.ExecuteAuditedAsync(
            AuditAction.RemoveClaim,
            resourceName,
            resourceName,
            () => ResourceClaimWorkflowHelper.RemoveClaimAsync(
                _configurationDbContext, _cacheInvalidator, _audit, resourceName, claim,
                CreateClaimBehavior(resourceName, claim), cancellationToken),
            cancellationToken);
    }

    private ResourceClaimBehavior<ApiResource, ApiResourceClaim, AdminMutationResult> CreateClaimBehavior(
        string name, ClaimType claimType) =>
        new(
            "API Resource",
            "API Resource",
            AdminMutationResult.Success(),
            AdminMutationResult.NotFoundResult(),
            message => AdminMutationResult.ConflictResult(nameof(AddApiResourceClaimCommand.ClaimType), message),
            ct => LoadTrackedResourceWithClaimAsync(name, claimType.Value, ct),
            resource => resource.UserClaims,
            _ => $"API Resource '{name}' or claim '{claimType}' was not found.");
}

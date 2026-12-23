using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IdentityServerProject.Services.Apis;

public sealed partial class ApiResourceEditorService
{
    public Task<AdminMutationResult> AttachScopeAsync(ScopeName name, ScopeName scopeName,
        CancellationToken cancellationToken = default)
    {
        string resourceName = TrimOrEmpty(name.Value);
        return _audit.ExecuteAuditedAsync(
            AuditAction.AttachScope,
            resourceName,
            resourceName,
            () => AttachScopeCoreAsync(resourceName, scopeName, cancellationToken),
            cancellationToken);
    }

    private async Task<AdminMutationResult> AttachScopeCoreAsync(string name, ScopeName scopeName,
        CancellationToken cancellationToken = default)
    {
        name = TrimOrEmpty(name);
        string scopeNameStr = TrimOrEmpty(scopeName.Value);

        ValidationErrorDictionary errors = ValidateAttachScopeInput(name, scopeNameStr);
        if (errors.HasErrors)
            return await _audit.AuditDeniedAsync(
                AuditAction.AttachScope, AuditReasonCode.ValidationFailed, name, name,
                "Scope attachment validation failed.",
                AdminMutationResult.ValidationFailure(errors),
                cancellationToken);

        ApiResource? entity = await LoadTrackedResourceWithScopeAsync(name, scopeNameStr, cancellationToken);
        if (entity is null)
            return await _audit.AuditDeniedAsync(
                AuditAction.AttachScope, AuditReasonCode.NotFound, name, name,
                $"API Resource '{name}' was not found.",
                AdminMutationResult.NotFoundResult(),
                cancellationToken);

        // The database may ignore letter case, so attach the name it holds rather than the one typed.
        string? storedScopeName = await _configurationDbContext.ApiScopes
            .AsNoTracking()
            .Where(s => s.Name == scopeNameStr)
            .Select(s => s.Name)
            .FirstOrDefaultAsync(cancellationToken);
        if (storedScopeName is null)
            return await _audit.AuditDeniedAsync(
                AuditAction.AttachScope, AuditReasonCode.NotFound, name, name,
                $"API Scope '{scopeNameStr}' was not found.",
                AdminMutationResult.NotFoundResult(),
                cancellationToken);

        // Only the scopes that the database matched to this name were loaded.
        if (entity.Scopes.Count > 0)
            return AdminMutationResult.Success();

        entity.Scopes.Add(new ApiResourceScope { Scope = storedScopeName });
        await _configurationDbContext.SaveChangesAsync(cancellationToken);

        await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.AttachScope, name, name,
            $"Attached scope '{storedScopeName}' to API Resource", cancellationToken);

        return AdminMutationResult.Success();
    }

    public Task<AdminMutationResult> CreateScopeAsync(
        CreateApiResourceScopeCommand command,
        CancellationToken cancellationToken = default)
    {
        string resourceName = TrimOrEmpty(command?.ResourceName.Value);
        return _audit.ExecuteAuditedAsync(
            AuditAction.CreateScope,
            resourceName,
            resourceName,
            () => CreateScopeCoreAsync(command!, cancellationToken),
            cancellationToken);
    }

    private async Task<AdminMutationResult> CreateScopeCoreAsync(CreateApiResourceScopeCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = TrimOrEmpty(command.ResourceName.Value);
        string scopeName = TrimOrEmpty(command.ScopeName);
        string? scopeDisplayName = NormalizeNullableString(command.DisplayName);

        ValidationErrorDictionary errors = ValidateCreateScopeInput(name, scopeName, scopeDisplayName);
        if (errors.HasErrors)
            return await _audit.AuditDeniedAsync(AuditAction.CreateScope, AuditReasonCode.ValidationFailed,
                name, name, "Scope creation validation failed.", AdminMutationResult.ValidationFailure(errors),
                cancellationToken);

        // Perform creation of global ApiScope and attachment to ApiResource in a single atomic transaction
        return await _configurationDbContext.ExecuteInTransactionAsync(async (transaction, ct) =>
        {
            ApiResource? entity = await LoadTrackedResourceAsync(name, ct);
            if (entity is null)
            {
                await transaction.RollbackAsync(ct);
                return await _audit.AuditDeniedAsync(AuditAction.CreateScope, AuditReasonCode.NotFound,
                    name, name, $"API Resource '{name}' was not found.", AdminMutationResult.NotFoundResult(), ct);
            }

            bool scopeCollision = await _configurationDbContext.ApiScopes.AsNoTracking()
                .AnyAsync(s => s.Name == scopeName, ct);
            bool identityResourceCollision = await _configurationDbContext.IdentityResources.AsNoTracking()
                .AnyAsync(r => r.Name == scopeName, ct);
            if (scopeCollision || identityResourceCollision)
            {
                string conflictMessage = $"A scope or identity resource named '{scopeName}' already exists.";
                await transaction.RollbackAsync(ct);
                return await _audit.AuditDeniedAsync(AuditAction.CreateScope, AuditReasonCode.NameCollision,
                    name, name, conflictMessage,
                    AdminMutationResult.ConflictResult(nameof(CreateApiResourceScopeCommand.ScopeName), conflictMessage), ct);
            }

            return await PersistCreatedScopeAsync(transaction, entity, name, scopeName, scopeDisplayName, ct);
        }, cancellationToken: cancellationToken);
    }

    public Task<AdminMutationResult> DetachScopeAsync(ScopeName name, ScopeName scopeName,
        CancellationToken cancellationToken = default)
    {
        string resourceName = TrimOrEmpty(name.Value);
        return _audit.ExecuteAuditedAsync(
            AuditAction.DetachScope,
            resourceName,
            resourceName,
            () => DetachScopeCoreAsync(resourceName, scopeName, cancellationToken),
            cancellationToken);
    }

    private async Task<AdminMutationResult> DetachScopeCoreAsync(string name, ScopeName scopeName,
        CancellationToken cancellationToken = default)
    {
        name = name?.Trim() ?? string.Empty;
        string scopeNameStr = scopeName.Value?.Trim() ?? string.Empty;

        ApiResource? entity = await LoadTrackedResourceWithScopeAsync(name, scopeNameStr, cancellationToken);
        ApiResourceScope? scope = entity?.Scopes.FirstOrDefault(s => s.Scope == scopeNameStr);
        if (entity is null || scope is null)
            return await _audit.AuditDeniedAsync(
                AuditAction.DetachScope, AuditReasonCode.NotFound, name, name,
                $"API Resource '{name}' or scope '{scopeNameStr}' was not found.",
                AdminMutationResult.NotFoundResult(),
                cancellationToken);

        entity.Scopes.Remove(scope);
        await _configurationDbContext.SaveChangesAsync(cancellationToken);

        await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.DetachScope, name, name,
            $"Detached scope '{scopeNameStr}' from API Resource", cancellationToken);

        return AdminMutationResult.Success();
    }

    private async Task<AdminMutationResult> PersistCreatedScopeAsync(
        IDbContextTransaction transaction,
        ApiResource entity,
        string resourceName,
        string scopeName,
        string? scopeDisplayName,
        CancellationToken cancellationToken)
    {
        try
        {
            _configurationDbContext.ApiScopes.Add(CreateApiScopeEntity(scopeName, scopeDisplayName));

            entity.Scopes ??= [];
            entity.Scopes.Add(new ApiResourceScope { Scope = scopeName });

            await _configurationDbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await _audit.AuditSucceededAsync(
                AuditAction.CreateScope, resourceName, resourceName,
                $"Created and attached new scope '{scopeName}' to API Resource", cancellationToken);

            return AdminMutationResult.Success();
        }
        catch (DbUpdateException ex) when (IsNameCollision(ex))
        {
            await transaction.RollbackAsync(cancellationToken);
            string conflictMessage = $"A scope or identity resource named '{scopeName}' already exists.";
            await _audit.AuditDeniedAsync(AuditAction.CreateScope, AuditReasonCode.NameCollision,
                resourceName, resourceName, conflictMessage, cancellationToken);
            return AdminMutationResult.ConflictResult(nameof(CreateApiResourceScopeCommand.ScopeName), conflictMessage);
        }
        catch (Exception)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private static ValidationErrorDictionary ValidateAttachScopeInput(string resourceName, string scopeName)
    {
        var errors = new ValidationErrorDictionary();
        AddIdentifierError(errors, "Name", "API Resource", resourceName);
        AddIdentifierError(errors, nameof(ScopeName), "Scope", scopeName);
        return errors;
    }

    private static ValidationErrorDictionary ValidateCreateScopeInput(
        string resourceName,
        string scopeName,
        string? scopeDisplayName)
    {
        var errors = new ValidationErrorDictionary();

        AddIdentifierError(errors, "Name", "API Resource", resourceName);

        if (string.IsNullOrWhiteSpace(scopeName))
            errors.AddError(nameof(CreateApiResourceScopeCommand.ScopeName), "Scope name is required.");
        else if (!ScopeValidationHelper.IsValidScopeName(scopeName))
            errors.AddError(nameof(CreateApiResourceScopeCommand.ScopeName), "Scope name contains invalid characters.");
        else if (scopeName.Length > ValidationConstants.MaxScopeNameLength)
            errors.AddError(nameof(CreateApiResourceScopeCommand.ScopeName),
                $"Scope name cannot exceed {ValidationConstants.MaxScopeNameLength} characters.");

        if (scopeDisplayName is not null && scopeDisplayName.Length > ValidationConstants.MaxDisplayNameLength)
            errors.AddError("ScopeDisplayName",
                $"Display name cannot exceed {ValidationConstants.MaxDisplayNameLength} characters.");

        return errors;
    }

    private static ApiScope CreateApiScopeEntity(string scopeName, string? scopeDisplayName) => new()
    {
        Name = scopeName,
        DisplayName = scopeDisplayName,
        Enabled = true
    };

    private static string TrimOrEmpty(string? value) => value?.Trim() ?? string.Empty;
}
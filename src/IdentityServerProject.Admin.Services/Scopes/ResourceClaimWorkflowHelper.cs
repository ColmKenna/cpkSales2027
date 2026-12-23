using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.Scopes;

/// <summary>
///     What differs between API resources, API scopes, and identity resources when a user claim is
///     added or removed.
/// </summary>
/// <param name="ResourceLabel">Names the kind of resource when an add finds no such resource.</param>
/// <param name="SuccessLabel">Names the resource in the audit entry for a completed change.</param>
/// <param name="CreateConflictResult">
///     Builds the result for an add the database refused as a duplicate, from an operator-facing message.
/// </param>
/// <param name="DescribeMissingClaim">
///     Audit details for a removal that found nothing to remove. Receives <c>null</c> when the
///     resource itself is missing.
/// </param>
/// <param name="CheckProtected">
///     Refuses a change to a protected resource. Runs for both add and remove, so a resource cannot be
///     guarded against one and left open to the other.
/// </param>
internal readonly record struct ResourceClaimBehavior<TEntity, TClaim, TResult>(
    string ResourceLabel,
    string SuccessLabel,
    TResult SucceededResult,
    TResult NotFoundResult,
    Func<string, TResult> CreateConflictResult,
    Func<CancellationToken, Task<TEntity?>> LoadEntityAsync,
    Func<TEntity, List<TClaim>> GetClaims,
    Func<TEntity?, string> DescribeMissingClaim,
    Func<AuditAction, TEntity, (string Details, TResult Result)?>? CheckProtected = null)
    where TEntity : class
    where TClaim : UserClaim, new();

/// <summary>
///     The shared add/remove workflow for user claims on configuration-store resources: load, guard,
///     change, save, invalidate the resource cache, then audit. Input validation stays with each
///     service because their result types report it differently.
/// </summary>
internal static class ResourceClaimWorkflowHelper
{
    public const string InvalidClaimTypeMessage = "Claim type is required and must not exceed the maximum length.";

    public static async Task<TResult> AddClaimAsync<TEntity, TClaim, TResult>(
        ConfigurationDbContext dbContext,
        IConfigurationStoreCacheInvalidator cacheInvalidator,
        CategoryAuditHelper audit,
        string name,
        ClaimType claimType,
        ResourceClaimBehavior<TEntity, TClaim, TResult> behavior,
        CancellationToken cancellationToken)
        where TEntity : class
        where TClaim : UserClaim, new()
    {
        TEntity? entity = await behavior.LoadEntityAsync(cancellationToken);
        if (entity is null)
            return await audit.AuditDeniedAsync(
                AuditAction.AddClaim, AuditReasonCode.NotFound, name, name,
                $"{behavior.ResourceLabel} '{name}' was not found.",
                behavior.NotFoundResult, cancellationToken);

        if (behavior.CheckProtected?.Invoke(AuditAction.AddClaim, entity) is { } denial)
            return await audit.AuditDeniedAsync(
                AuditAction.AddClaim, AuditReasonCode.ProtectedResource, name, name,
                denial.Details, denial.Result, cancellationToken);

        // Adding a claim the resource already has is a successful no-op, with no audit entry.
        List<TClaim> claims = behavior.GetClaims(entity);
        if (claims.Any(c => c.Type == claimType.Value))
            return behavior.SucceededResult;

        var claim = new TClaim { Type = claimType.Value };
        claims.Add(claim);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (UniqueConstraintViolationDetector.IsUniqueConstraintViolation(ex))
        {
            // The check above is case-sensitive, but the unique index follows the database collation and
            // may not be. Another administrator may also have added the claim since it was loaded.
            claims.Remove(claim);
            string message = $"A claim type matching '{claimType}' already exists on this resource. " +
                             "Claim types that differ only in letter case may count as the same.";
            return await audit.AuditDeniedAsync(
                AuditAction.AddClaim, AuditReasonCode.NameCollision, name, name,
                message, behavior.CreateConflictResult(message), cancellationToken);
        }

        await InvalidateAndAuditAsync(cacheInvalidator, audit, AuditAction.AddClaim, name,
            $"Added claim '{claimType}' to {behavior.SuccessLabel}", cancellationToken);

        return behavior.SucceededResult;
    }

    public static async Task<TResult> RemoveClaimAsync<TEntity, TClaim, TResult>(
        ConfigurationDbContext dbContext,
        IConfigurationStoreCacheInvalidator cacheInvalidator,
        CategoryAuditHelper audit,
        string name,
        ClaimType claimType,
        ResourceClaimBehavior<TEntity, TClaim, TResult> behavior,
        CancellationToken cancellationToken)
        where TEntity : class
        where TClaim : UserClaim, new()
    {
        TEntity? entity = await behavior.LoadEntityAsync(cancellationToken);

        // Checked before looking for the claim, so a protected resource always reports why it refused.
        if (entity is not null &&
            behavior.CheckProtected?.Invoke(AuditAction.RemoveClaim, entity) is { } denial)
            return await audit.AuditDeniedAsync(
                AuditAction.RemoveClaim, AuditReasonCode.ProtectedResource, name, name,
                denial.Details, denial.Result, cancellationToken);

        List<TClaim>? claims = entity is null ? null : behavior.GetClaims(entity);
        TClaim? claim = claims?.FirstOrDefault(c => c.Type == claimType.Value);
        if (claims is null || claim is null)
            return await audit.AuditDeniedAsync(
                AuditAction.RemoveClaim, AuditReasonCode.NotFound, name, name,
                behavior.DescribeMissingClaim(entity), behavior.NotFoundResult, cancellationToken);

        claims.Remove(claim);
        await dbContext.SaveChangesAsync(cancellationToken);
        await InvalidateAndAuditAsync(cacheInvalidator, audit, AuditAction.RemoveClaim, name,
            $"Removed claim '{claimType}' from {behavior.SuccessLabel}", cancellationToken);

        return behavior.SucceededResult;
    }

    private static async Task InvalidateAndAuditAsync(
        IConfigurationStoreCacheInvalidator cacheInvalidator,
        CategoryAuditHelper audit,
        AuditAction action,
        string name,
        string details,
        CancellationToken cancellationToken)
    {
        await cacheInvalidator.InvalidateResourcesAsync(cancellationToken);
        await audit.AuditSucceededAsync(action, name, name, details, cancellationToken);
    }
}

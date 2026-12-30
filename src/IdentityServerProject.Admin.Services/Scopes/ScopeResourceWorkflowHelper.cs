using Duende.IdentityServer.EntityFramework.DbContexts;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.Scopes;

internal readonly record struct ScopedResourceDeleteBehavior<TEntity, TResult>(
    string ResourceLabel,
    TResult DeletedResult,
    TResult NotFoundResult,
    TResult BlockedResult,
    Func<CancellationToken, Task<TEntity?>> LoadEntityAsync,
    Func<TEntity, string?> GetDisplayName,
    Action<TEntity> RemoveEntity,
    Func<TEntity, (AuditReasonCode Reason, string Details)?>? CheckBlocked = null)
    where TEntity : class
    where TResult : struct, Enum;

internal interface IScopedResourceRow
{
    string Name { get; }
    string? DisplayName { get; }
    int ClientReferenceCount { get; set; }
}

internal static class ScopeResourceWorkflowHelper
{
    public static async Task<ListResult<T>> ListAsync<T>(
        IQueryable<T> rows, ListQuery query, IScopeUsageService usage, CancellationToken cancellationToken)
        where T : class, IScopedResourceRow
    {
        if (!string.IsNullOrWhiteSpace(query.Filter))
        {
            string pattern = $"{LikeExtensions.EscapeLikePattern(query.Filter.Trim())}%";
            rows = rows.Where(row => EF.Functions.Like(row.Name, pattern) ||
                (row.DisplayName != null && EF.Functions.Like(row.DisplayName, pattern)));
        }

        Pagination pagination = query.Pagination.Normalize();
        int total = await rows.CountAsync(cancellationToken);
        List<T> items = await rows.OrderBy(row => row.Name).ThenBy(row => row.DisplayName)
            .Skip(pagination.Skip).Take(pagination.PageSize).ToListAsync(cancellationToken);
        if (items.Count > 0)
        {
            var names = ScopeSet.FromStrings(items.Select(item => item.Name));
            ScopeUsageCounts counts = await usage.GetClientReferenceCountsAsync(names, cancellationToken);
            foreach (T item in items)
                item.ClientReferenceCount = counts[ScopeName.Create(item.Name)];
        }

        return new ListResult<T>
        {
            Items = items,
            TotalCount = total,
            PageNumber = pagination.PageNumber,
            PageSize = pagination.PageSize
        };
    }

    public static async Task<AdminMutationResult?> ValidateCreateNameAsync(
        CategoryAuditHelper audit,
        string name,
        string targetName,
        string nameLabel,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            string message = $"{nameLabel} name is required.";
            return await audit.AuditDeniedAsync(
                AuditAction.Create, AuditReasonCode.ValidationFailed, name, targetName,
                message, AdminMutationResult.ValidationFailure(string.Empty, message), cancellationToken);
        }

        if (!ScopeValidationHelper.IsValidScopeName(name))
        {
            string message = $"{nameLabel} name contains invalid characters. Spaces are not allowed.";
            return await audit.AuditDeniedAsync(
                AuditAction.Create, AuditReasonCode.ValidationFailed, name, targetName,
                message, AdminMutationResult.ValidationFailure(string.Empty, message), cancellationToken);
        }

        return null;
    }

    /// <summary>
    ///     Refuses a name that is already taken. The sets are checked in order, and the first one that holds
    ///     the name decides the message.
    /// </summary>
    public static async Task<AdminMutationResult?> CheckCreateNameCollisionAsync(
        CategoryAuditHelper audit,
        string name,
        string targetName,
        (IQueryable<string> Names, string CollisionMessage)[] takenNames,
        CancellationToken cancellationToken)
    {
        foreach ((IQueryable<string> names, string message) in takenNames)
            if (await names.AnyAsync(taken => taken == name, cancellationToken))
                return await audit.AuditDeniedAsync(
                    AuditAction.Create, AuditReasonCode.NameCollision, name, targetName,
                    message, AdminMutationResult.ConflictResult(string.Empty, message), cancellationToken);

        return null;
    }

    /// <summary>
    ///     Saves what changed, then clears the caches that hold it, and only then records that it succeeded, so
    ///     neither the caches nor the audit log are ahead of the database.
    /// </summary>
    public static async Task SaveAndAuditAsync(
        ConfigurationDbContext dbContext,
        IConfigurationStoreCacheInvalidator cacheInvalidator,
        CategoryAuditHelper audit,
        AuditAction action,
        string name,
        string targetName,
        string details,
        CancellationToken cancellationToken)
    {
        await dbContext.SaveChangesAsync(cancellationToken);
        await cacheInvalidator.InvalidateResourcesAsync(cancellationToken);
        await audit.AuditSucceededAsync(action, name, targetName, details, cancellationToken);
    }

    public static async Task<TResult> DeleteScopedResourceAsync<TEntity, TResult>(
        ConfigurationDbContext dbContext,
        IScopeUsageService scopeUsageService,
        IConfigurationStoreCacheInvalidator cacheInvalidator,
        CategoryAuditHelper audit,
        string name,
        ScopedResourceDeleteBehavior<TEntity, TResult> behavior,
        CancellationToken cancellationToken)
        where TEntity : class
        where TResult : struct, Enum
    {
        string targetName = name;
        try
        {
            DeleteAttempt<TResult> attempt = await dbContext.ExecuteSerializableAsync(async ct =>
            {
                TEntity? entity = await behavior.LoadEntityAsync(ct);

                if (entity is null)
                {
                    targetName = name;
                    return TransactionOutcome.Rollback(new DeleteAttempt<TResult>(
                        behavior.NotFoundResult, AuditReasonCode.NotFound,
                        $"{behavior.ResourceLabel} '{name}' was not found."));
                }

                targetName = behavior.GetDisplayName(entity) ?? name;

                if (behavior.CheckBlocked?.Invoke(entity) is { } blocked)
                    return TransactionOutcome.Rollback(new DeleteAttempt<TResult>(
                        behavior.BlockedResult, blocked.Reason, blocked.Details));

                ScopeUsageCounts referenceCounts = await scopeUsageService.GetClientReferenceCountsAsync(
                    ScopeSet.FromStrings([name]), ct);
                if (referenceCounts[ScopeName.Create(name)] > 0)
                    return TransactionOutcome.Rollback(new DeleteAttempt<TResult>(
                        behavior.BlockedResult, AuditReasonCode.ReferencedResource,
                        $"{behavior.ResourceLabel} '{name}' is referenced by one or more clients."));

                behavior.RemoveEntity(entity);
                return TransactionOutcome.Commit(new DeleteAttempt<TResult>(
                    behavior.DeletedResult, AuditReasonCode.Succeeded, null));
            }, cancellationToken);

            if (!EqualityComparer<TResult>.Default.Equals(attempt.Outcome, behavior.DeletedResult))
                return await audit.AuditDeniedAsync(
                    AuditAction.Delete, attempt.DeniedReason, name, targetName,
                    attempt.DeniedDetails, attempt.Outcome, cancellationToken);

            await cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await audit.AuditSucceededAsync(
                AuditAction.Delete, name, targetName,
                $"Deleted {behavior.ResourceLabel} '{name}'", cancellationToken);
            return behavior.DeletedResult;
        }
        catch (Exception ex)
        {
            await audit.AuditFailedAsync(AuditAction.Delete, name, targetName, ex, cancellationToken);
            throw;
        }
    }

    private readonly record struct DeleteAttempt<TResult>(
        TResult Outcome,
        AuditReasonCode DeniedReason,
        string? DeniedDetails);
}

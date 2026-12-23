using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Users;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Services.Grants;

/// <summary>The grants removed from a set of users, with the clients that held them. Every user has an entry.</summary>
public sealed record RevokedUserGrants(int Count, IReadOnlyDictionary<string, HashSet<string>> ClientIdsByUser);

/// <summary>
///     Deletes users' persisted grants and tells the clients that held them to sign those users out.
///     Clients are told separately, after the deletion is saved, so one that cannot be reached never
///     undoes it.
/// </summary>
public sealed class UserGrantRevoker(
    PersistedGrantDbContext persistedGrantDbContext,
    IServiceScopeFactory scopeFactory,
    IAuditWriter auditWriter,
    BackChannelLogoutPolicy backChannelLogoutPolicy)
{
    private const int BatchSize = 500;
    private readonly IAuditWriter _auditWriter = auditWriter;
    private readonly BackChannelLogoutPolicy _backChannelLogoutPolicy = backChannelLogoutPolicy;
    private readonly PersistedGrantDbContext _persistedGrantDbContext = persistedGrantDbContext;
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;

    public Task<int> CountAsync(UserId userId, CancellationToken cancellationToken) =>
        _persistedGrantDbContext.PersistedGrants
            .AsNoTracking()
            .CountAsync(g => g.SubjectId == userId, cancellationToken);

    /// <summary>Deletes a user's grants without finding out which clients held them.</summary>
    public Task DeleteAsync(UserId userId, CancellationToken cancellationToken) =>
        _persistedGrantDbContext.ExecuteInTransactionAsync(async (transaction, ct) =>
        {
            await _persistedGrantDbContext.PersistedGrants
                .Where(g => g.SubjectId == userId)
                .ExecuteDeleteAsync(ct);

            await transaction.CommitAsync(ct);
        }, cancellationToken: cancellationToken);

    public async Task<RevokedUserGrants> RevokeAsync(
        IReadOnlyCollection<string> userIds, CancellationToken cancellationToken)
    {
        // SQL Server ignores case when it matches IDs, so a grant can return an ID in another case.
        StringComparer idComparer = StringComparer.OrdinalIgnoreCase;
        var clientIdsByUser = userIds.Distinct(idComparer)
            .ToDictionary(id => id, _ => new HashSet<string>(StringComparer.Ordinal), idComparer);
        int count = 0;
        if (clientIdsByUser.Count == 0)
            return new RevokedUserGrants(count, clientIdsByUser);

        await _persistedGrantDbContext.ExecuteInTransactionAsync(async (transaction, ct) =>
        {
            // The database can run this again after a transient failure.
            count = 0;
            foreach (HashSet<string> clientIds in clientIdsByUser.Values)
                clientIds.Clear();

            foreach (string[] batch in clientIdsByUser.Keys.Chunk(BatchSize))
                count += await RevokeBatchAsync(batch, clientIdsByUser, ct);

            await transaction.CommitAsync(ct);
        }, cancellationToken: cancellationToken);

        return new RevokedUserGrants(count, clientIdsByUser);
    }

    private async Task<int> RevokeBatchAsync(
        string[] userIds,
        Dictionary<string, HashSet<string>> clientIdsByUser,
        CancellationToken cancellationToken)
    {
        var holders = await _persistedGrantDbContext.PersistedGrants
            .Where(g => g.SubjectId != null && userIds.Contains(g.SubjectId) && g.ClientId != null && g.ClientId != "")
            .Select(g => new { g.SubjectId, g.ClientId })
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var holder in holders)
            if (clientIdsByUser.TryGetValue(holder.SubjectId!, out HashSet<string>? clientIds))
                clientIds.Add(holder.ClientId!);

        return await _persistedGrantDbContext.PersistedGrants
            .Where(g => g.SubjectId != null && userIds.Contains(g.SubjectId))
            .ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>
    ///     Tells the clients that held the grants to sign the users out. A failure for one user is audited
    ///     and does not stop the others. Cancelling the request does.
    /// </summary>
    /// <param name="revoked">The result of <see cref="RevokeAsync" />.</param>
    /// <param name="userName">Names the user in the audit log, when there is only one.</param>
    /// <param name="cancellationToken">Cancels the notifications that have not finished.</param>
    /// <returns>Whether every user's clients were told.</returns>
    public async Task<bool> NotifyClientsAsync(
        RevokedUserGrants revoked, string? userName, CancellationToken cancellationToken)
    {
        int failures = 0;
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = _backChannelLogoutPolicy.MaxConcurrency,
            CancellationToken = cancellationToken
        };

        await Parallel.ForEachAsync(revoked.ClientIdsByUser, parallelOptions, async (user, ct) =>
        {
            try
            {
                await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IBackChannelLogoutService>()
                    .SendLogoutNotificationsAsync(
                        new LogoutNotificationContext { SubjectId = user.Key, ClientIds = user.Value }, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref failures);
                await _auditWriter.WriteAsync(new AdminAuditEvent(
                    AuditCategory.User, AuditAction.SendBackChannelLogout, AuditOutcome.Failed,
                    AuditReasonCode.NotificationFailure, user.Key, userName ?? user.Key,
                    Details: $"Back-channel logout notification failed ({ex.GetType().Name})"), ct);
            }
        });

        return failures == 0;
    }
}

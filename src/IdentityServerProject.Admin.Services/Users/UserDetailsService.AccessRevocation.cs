using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Grants;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Services.Users;

public sealed partial class UserDetailsService
{
    public async Task<UserAccessRevokeResult> RevokeUserAccessAsync(UserActionContext context,
        CancellationToken cancellationToken = default)
    {
        UserId userId = context.Target;
        if (string.IsNullOrWhiteSpace(userId))
            return await _audit.AuditDeniedAsync(
                AuditAction.RevokeUserAccess, AuditReasonCode.NotFound, userId, userId,
                "User not found.", UserAccessRevokeResult.Failed("User not found.", AdminMutationStatus.NotFound),
                cancellationToken);

        string targetName = userId.Value;
        RevokedUserGrants revoked;

        try
        {
            UserActionOutcome rotation = await _store.RotateSecurityStampAsync(context, cancellationToken);
            targetName = rotation.TargetName;

            if (rotation.Status == UserActionStatus.UserNotFound)
                return await _audit.AuditDeniedAsync(
                    AuditAction.RevokeUserAccess, AuditReasonCode.NotFound, userId, userId,
                    "User not found.", UserAccessRevokeResult.Failed("User not found.", AdminMutationStatus.NotFound),
                    cancellationToken);

            if (rotation.Status == UserActionStatus.SelfActionBlocked)
            {
                const string message =
                    "You cannot revoke your own access from this page. Ask another administrator to do this if needed.";
                return await _audit.AuditDeniedAsync(
                    AuditAction.RevokeUserAccess, AuditReasonCode.SelfAction, userId, targetName,
                    message, UserAccessRevokeResult.Failed(message), cancellationToken);
            }

            revoked = await _grants.RevokeAsync([userId.Value], cancellationToken);

            await _audit.AuditSucceededAsync(
                AuditAction.RevokeUserAccess, userId, targetName,
                $"Rotated the security stamp and revoked {revoked.Count} persisted grant(s)",
                cancellationToken);
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.RevokeUserAccess, userId, targetName, ex, cancellationToken);
            throw;
        }

        bool clientsNotified = await _grants.NotifyClientsAsync(revoked, targetName, cancellationToken);
        return UserAccessRevokeResult.Succeeded(
            revoked.Count,
            clientsNotified
                ? null
                : "Access was revoked locally, but one or more clients could not be notified.");
    }
}

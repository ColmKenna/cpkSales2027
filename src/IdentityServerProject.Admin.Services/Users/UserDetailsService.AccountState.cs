using IdentityServerProject.Services.AuditLogs;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.Users;

public sealed partial class UserDetailsService
{
    public Task<PasswordResetResult> ResetPasswordAsync(UserId userId, string newPassword,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.ResetPassword,
            userId.Value,
            userId.Value,
            () => ResetPasswordCoreAsync(userId, newPassword, cancellationToken),
            cancellationToken);

    private async Task<PasswordResetResult> ResetPasswordCoreAsync(UserId userId, string newPassword,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(newPassword))
            return await _audit.AuditDeniedAsync(
                AuditAction.ResetPassword, AuditReasonCode.ValidationFailed, userId, userId,
                "Password is required.", PasswordResetResult.Failed("Password is required."), cancellationToken);

        UserActionOutcome outcome = await _store.ResetPasswordAsync(userId, newPassword, cancellationToken);
        if (outcome.Status != UserActionStatus.Succeeded)
        {
            (AuditReasonCode reasonCode, string message) = outcome.Status == UserActionStatus.UserNotFound
                ? (AuditReasonCode.NotFound, "User not found.")
                : (AuditReasonCode.ValidationFailed, outcome.ErrorMessage!);
            return await _audit.AuditDeniedAsync(
                AuditAction.ResetPassword, reasonCode, userId, outcome.TargetName,
                message, PasswordResetResult.Failed(message), cancellationToken);
        }

        await _audit.AuditSucceededAsync(
            AuditAction.ResetPassword, userId, outcome.TargetName,
            "Password was reset by administrator", cancellationToken);

        (_, List<string> clientIds) = await DeletePersistedGrantsAsync(userId, cancellationToken);

        // External I/O is deliberately outside both database transactions. A failed client
        // notification cannot roll back the committed password reset or grant deletion.
        string? warningMessage = await SendBackChannelLogoutNotificationsAsync(
            userId,
            outcome.TargetName,
            clientIds,
            "Password was reset and access was revoked locally, but one or more clients could not be notified.",
            cancellationToken);

        return PasswordResetResult.Succeeded(warningMessage);
    }

    public Task<UserActionResult> ResetTwoFactorAsync(UserActionContext context,
        CancellationToken cancellationToken = default)
    {
        const string selfActionMessage = "Turn off your own two-factor sign-in on your account page.";
        return ExecuteUserActionAsync(
            AuditAction.ResetTwoFactor,
            context,
            _store.ResetTwoFactorAsync,
            new UserActionText(
                SucceededDetails: "Two-factor sign-in was turned off by administrator",
                SelfActionDetails: selfActionMessage,
                SelfActionMessage: selfActionMessage),
            cancellationToken);
    }

    public Task<UserActionResult> SuspendUserAsync(UserActionContext context,
        CancellationToken cancellationToken = default) =>
        ExecuteUserActionAsync(
            AuditAction.SuspendUser,
            context,
            _store.SuspendUserAsync,
            new UserActionText(
                SucceededDetails: "User suspended manually by administrator",
                SelfActionDetails: "Cannot suspend your own account.",
                SelfActionMessage: "You cannot suspend your own account.",
                FailureMessage: "Failed to suspend user."),
            cancellationToken);

    public Task<UserUnlockResult> UnlockUserAsync(UserId userId, CancellationToken cancellationToken = default) =>
        UserUnlockWorkflow.UnlockAsync(_store, _audit, userId, cancellationToken);

    public Task<UserActionResult> DeleteUserAsync(UserActionContext context,
        CancellationToken cancellationToken = default) =>
        ExecuteUserActionAsync(
            AuditAction.DeleteUser,
            context,
            _store.DeleteUserAsync,
            new UserActionText(
                SucceededDetails: "User deleted manually by administrator",
                SelfActionDetails: "Cannot delete your own account.",
                SelfActionMessage: "You cannot delete your own account.",
                FailureMessage: "Failed to delete user."),
            cancellationToken,
            onSucceeded: targetName => DeleteGrantsOfDeletedUserAsync(context.Target, targetName, cancellationToken));

    private Task<UserActionResult> ExecuteUserActionAsync(
        AuditAction action,
        UserActionContext context,
        Func<UserActionContext, CancellationToken, Task<UserActionOutcome>> execute,
        UserActionText text,
        CancellationToken cancellationToken,
        Func<string, Task>? onSucceeded = null) =>
        _audit.ExecuteAuditedAsync(
            action,
            context.Target.Value,
            context.Target.Value,
            async () =>
            {
                UserActionOutcome outcome = await execute(context, cancellationToken);
                if (outcome.Status != UserActionStatus.Succeeded)
                    return await DenyUserActionAsync(action, context.Target, outcome, text, cancellationToken);

                if (onSucceeded is not null)
                    await onSucceeded(outcome.TargetName);

                await _audit.AuditSucceededAsync(
                    action, context.Target, outcome.TargetName, text.SucceededDetails, cancellationToken);
                return UserActionResult.Succeeded();
            },
            cancellationToken);

    private Task<UserActionResult> DenyUserActionAsync(
        AuditAction action,
        UserId userId,
        UserActionOutcome outcome,
        UserActionText text,
        CancellationToken cancellationToken)
    {
        string failureMessage = text.FailureMessage ?? outcome.ErrorMessage ?? string.Empty;
        (AuditReasonCode reasonCode, string details, string message) = outcome.Status switch
        {
            UserActionStatus.UserNotFound => (AuditReasonCode.NotFound, "User not found.", "User not found."),
            UserActionStatus.SelfActionBlocked =>
                (AuditReasonCode.SelfAction, text.SelfActionDetails, text.SelfActionMessage),
            _ => (AuditReasonCode.ValidationFailed, failureMessage, failureMessage)
        };

        return _audit.AuditDeniedAsync(
            action, reasonCode, userId, outcome.TargetName,
            details, UserActionResult.Failed(message), cancellationToken);
    }

    // The user is already gone, so a failure here is recorded without failing the deletion.
    private async Task DeleteGrantsOfDeletedUserAsync(
        UserId userId, string targetName, CancellationToken cancellationToken)
    {
        try
        {
            await _persistedGrantDbContext.ExecuteInTransactionAsync(async (transaction, ct) =>
            {
                await _persistedGrantDbContext.PersistedGrants
                    .Where(g => g.SubjectId == userId)
                    .ExecuteDeleteAsync(ct);

                await transaction.CommitAsync(ct);
            }, cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(
                AuditAction.RemoveGrantsOnUserDelete, userId, targetName, ex, cancellationToken);
        }
    }

    /// <summary>What an action writes to the audit log ("Details") and tells the administrator ("Message").</summary>
    /// <param name="FailureMessage">Used for both. Null uses the reason that Identity gave.</param>
    private sealed record UserActionText(
        string SucceededDetails,
        string SelfActionDetails,
        string SelfActionMessage,
        string? FailureMessage = null);
}

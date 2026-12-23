using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Grants;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Services.Users;

public sealed partial class UserDetailsService
{
    public async Task<PasswordResetResult> ResetPasswordAsync(UserId userId, string newPassword,
        CancellationToken cancellationToken = default)
    {
        PasswordResetAttempt attempt = await _audit.ExecuteAuditedAsync(
            AuditAction.ResetPassword,
            userId.Value,
            userId.Value,
            () => ResetPasswordAndRevokeGrantsAsync(userId, newPassword, cancellationToken),
            cancellationToken);
        if (attempt.RevokedGrants is null)
            return PasswordResetResult.Failed(attempt.ErrorMessage!);

        bool clientsNotified =
            await _grants.NotifyClientsAsync(attempt.RevokedGrants, attempt.TargetName, cancellationToken);
        return PasswordResetResult.Succeeded(clientsNotified
            ? null
            : "Password was reset and access was revoked locally, but one or more clients could not be notified.");
    }

    private async Task<PasswordResetAttempt> ResetPasswordAndRevokeGrantsAsync(
        UserId userId, string newPassword, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(newPassword))
            return await DenyAsync(AuditReasonCode.ValidationFailed, userId.Value, "Password is required.");

        UserActionOutcome outcome = await _store.ResetPasswordAsync(userId, newPassword, cancellationToken);
        if (outcome.Status == UserActionStatus.UserNotFound)
            return await DenyAsync(AuditReasonCode.NotFound, outcome.TargetName, "User not found.");
        if (outcome.Status != UserActionStatus.Succeeded)
            return await DenyAsync(AuditReasonCode.ValidationFailed, outcome.TargetName, outcome.ErrorMessage!);

        await _audit.AuditSucceededAsync(
            AuditAction.ResetPassword, userId, outcome.TargetName,
            "Password was reset by administrator", cancellationToken);
        return new PasswordResetAttempt(
            outcome.TargetName, await _grants.RevokeAsync([userId.Value], cancellationToken));

        Task<PasswordResetAttempt> DenyAsync(AuditReasonCode reasonCode, string targetName, string message) =>
            _audit.AuditDeniedAsync(
                AuditAction.ResetPassword, reasonCode, userId, targetName, message,
                new PasswordResetAttempt(targetName, RevokedGrants: null, message), cancellationToken);
    }

    private sealed record PasswordResetAttempt(
        string TargetName, RevokedUserGrants? RevokedGrants, string? ErrorMessage = null);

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

    public async Task<UserActionResult> DeleteUserAsync(UserActionContext context,
        CancellationToken cancellationToken = default)
    {
        string targetName = context.Target.Value;
        UserActionResult result = await ExecuteUserActionAsync(
            AuditAction.DeleteUser,
            context,
            async (target, ct) =>
            {
                UserActionOutcome outcome = await _store.DeleteUserAsync(target, ct);
                targetName = outcome.TargetName;
                return outcome;
            },
            new UserActionText(
                SucceededDetails: "User deleted manually by administrator",
                SelfActionDetails: "Cannot delete your own account.",
                SelfActionMessage: "You cannot delete your own account.",
                FailureMessage: "Failed to delete user."),
            cancellationToken);

        return result.Success
            ? UserActionResult.Succeeded(
                await EndAccessOfDeletedUserAsync(context.Target, targetName, cancellationToken))
            : result;
    }

    private Task<UserActionResult> ExecuteUserActionAsync(
        AuditAction action,
        UserActionContext context,
        Func<UserActionContext, CancellationToken, Task<UserActionOutcome>> execute,
        UserActionText text,
        CancellationToken cancellationToken) =>
        _audit.ExecuteAuditedAsync(
            action,
            context.Target.Value,
            context.Target.Value,
            async () =>
            {
                UserActionOutcome outcome = await execute(context, cancellationToken);
                if (outcome.Status != UserActionStatus.Succeeded)
                    return await DenyUserActionAsync(action, context.Target, outcome, text, cancellationToken);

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
        (AuditReasonCode reasonCode, AdminMutationStatus status, string details, string message) = outcome.Status switch
        {
            UserActionStatus.UserNotFound =>
                (AuditReasonCode.NotFound, AdminMutationStatus.NotFound, "User not found.", "User not found."),
            UserActionStatus.SelfActionBlocked =>
                (AuditReasonCode.SelfAction, AdminMutationStatus.Denied, text.SelfActionDetails, text.SelfActionMessage),
            _ => (AuditReasonCode.ValidationFailed, AdminMutationStatus.ValidationFailed, failureMessage, failureMessage)
        };

        return _audit.AuditDeniedAsync(
            action, reasonCode, userId, outcome.TargetName,
            details, UserActionResult.Failed(message, status), cancellationToken);
    }

    /// <summary>
    ///     Deletes the grants of a deleted user and tells the clients that held them. The user is already
    ///     gone, so a failure here is recorded without failing the deletion.
    /// </summary>
    /// <returns>What the administrator should know, or null when everything worked.</returns>
    private async Task<string?> EndAccessOfDeletedUserAsync(
        UserId userId, string targetName, CancellationToken cancellationToken)
    {
        RevokedUserGrants revoked;
        try
        {
            revoked = await _grants.RevokeAsync([userId.Value], cancellationToken);
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(
                AuditAction.RemoveGrantsOnUserDelete, userId, targetName, ex, cancellationToken);
            return "The user was deleted, but their access to clients could not be removed.";
        }

        return await _grants.NotifyClientsAsync(revoked, targetName, cancellationToken)
            ? null
            : "The user was deleted, but one or more clients could not be notified.";
    }

    /// <summary>What an action writes to the audit log ("Details") and tells the administrator ("Message").</summary>
    /// <param name="FailureMessage">Used for both. Null uses the reason that Identity gave.</param>
    private sealed record UserActionText(
        string SucceededDetails,
        string SelfActionDetails,
        string SelfActionMessage,
        string? FailureMessage = null);
}

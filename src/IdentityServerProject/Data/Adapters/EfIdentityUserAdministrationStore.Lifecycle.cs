using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;

namespace IdentityServerProject.Data.Adapters;

public sealed partial class EfIdentityUserAdministrationStore
{
    public async Task<UserUnlockOutcome> UnlockUserAsync(
        UserId userId, CancellationToken cancellationToken = default)
    {
        string userIdValue = userId.Value ?? string.Empty;
        ApplicationUser? user = await _userManager.FindByIdAsync(userIdValue);
        if (user is null) return new UserUnlockOutcome(UserUnlockResult.NotFound, userIdValue);

        string targetName = user.UserName ?? user.Id;

        IdentityResult lockoutResult = await _userManager.SetLockoutEndDateAsync(user, null);
        if (!lockoutResult.Succeeded) return new UserUnlockOutcome(UserUnlockResult.Failed(lockoutResult), targetName);

        IdentityResult resetResult = await _userManager.ResetAccessFailedCountAsync(user);
        if (!resetResult.Succeeded) return new UserUnlockOutcome(UserUnlockResult.Failed(resetResult), targetName);

        return new UserUnlockOutcome(UserUnlockResult.Succeeded, targetName);
    }

    public async Task<UserCreateOutcome> CreateUserAsync(
        UserCreateInputModel input, CancellationToken cancellationToken = default)
    {
        string userName = input.UserName?.Trim() ?? string.Empty;
        string? fullName = string.IsNullOrWhiteSpace(input.FullName) ? null : input.FullName.Trim();
        var user = new ApplicationUser
        {
            UserName = userName,
            Email = input.Email.Trim(),
            FullName = fullName,
            NormalizedFullName = ApplicationUser.NormalizeFullName(fullName),
            EmailConfirmed = true
        };

        IdentityResult result = await _userManager.CreateAsync(user, input.Password);
        if (!result.Succeeded)
        {
            AuditReasonCode reasonCode =
                result.Errors.Any(e => e.Code.StartsWith("Duplicate", StringComparison.Ordinal))
                    ? AuditReasonCode.NameCollision
                    : AuditReasonCode.ValidationFailed;
            return new UserCreateOutcome(UserCreateResult.Failed(result.Errors.Select(e => e.Description).ToList()),
                reasonCode);
        }

        return new UserCreateOutcome(UserCreateResult.Succeeded(user.Id), AuditReasonCode.Succeeded);
    }

    public async Task<UserActionOutcome> RotateSecurityStampAsync(
        UserActionContext context, CancellationToken cancellationToken = default)
    {
        UserActionOutcome outcome = await ExecuteOnAnotherUserAsync(
            context,
            user => _userManager.UpdateSecurityStampAsync(user),
            endsSessions: true,
            cancellationToken);
        return outcome.Status == UserActionStatus.ValidationFailed
            ? throw new InvalidOperationException("The user's security stamp could not be updated.")
            : outcome;
    }

    public Task<UserActionOutcome> ResetPasswordAsync(
        UserId userId, string newPassword, CancellationToken cancellationToken = default) =>
        ExecuteUserActionAsync(
            userId,
            async user =>
            {
                string token = await _userManager.GeneratePasswordResetTokenAsync(user);
                return await _userManager.ResetPasswordAsync(user, token, newPassword);
            },
            endsSessions: true,
            cancellationToken);

    public Task<UserActionOutcome> ResetTwoFactorAsync(
        UserActionContext context, CancellationToken cancellationToken = default) =>
        ExecuteOnAnotherUserAsync(
            context,
            async user =>
            {
                IdentityResult disabled = await _userManager.SetTwoFactorEnabledAsync(user, false);
                // A new key, so the lost device cannot be used if two-factor is turned on again.
                return disabled.Succeeded ? await _userManager.ResetAuthenticatorKeyAsync(user) : disabled;
            },
            endsSessions: true,
            cancellationToken);

    public Task<UserActionOutcome> SuspendUserAsync(
        UserActionContext context, CancellationToken cancellationToken = default) =>
        ExecuteOnAnotherUserAsync(
            context,
            user => _userManager.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue),
            endsSessions: false,
            cancellationToken);

    public Task<UserActionOutcome> DeleteUserAsync(
        UserActionContext context, CancellationToken cancellationToken = default) =>
        ExecuteOnAnotherUserAsync(
            context,
            user => _userManager.DeleteAsync(user),
            endsSessions: true,
            cancellationToken);

    /// <summary>Runs an action that administrators may not use on themselves.</summary>
    private Task<UserActionOutcome> ExecuteOnAnotherUserAsync(
        UserActionContext context,
        Func<ApplicationUser, Task<IdentityResult>> action,
        bool endsSessions,
        CancellationToken cancellationToken) =>
        ExecuteUserActionAsync(context.Target, action, endsSessions, cancellationToken, context.ActingUser?.Value);

    private Task<UserActionOutcome> ExecuteUserActionAsync(
        UserId userId,
        Func<ApplicationUser, Task<IdentityResult>> action,
        bool endsSessions,
        CancellationToken cancellationToken,
        string? blockedUserId = null)
    {
        string userIdValue = userId.Value ?? string.Empty;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new UserActionOutcome(UserActionStatus.UserNotFound, userIdValue),
            (user, targetName) =>
                IsSelfAction(blockedUserId, user.Id)
                    ? Task.FromResult(new UserActionOutcome(UserActionStatus.SelfActionBlocked, targetName))
                    : ExecuteIdentityTransactionAsync(
                        () => action(user),
                        () => new UserActionOutcome(UserActionStatus.Succeeded, targetName),
                        error => new UserActionOutcome(UserActionStatus.ValidationFailed, targetName, error),
                        cancellationToken,
                        onCommitted: endsSessions
                            ? () => _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, cancellationToken)
                            : null),
            cancellationToken);
    }
}

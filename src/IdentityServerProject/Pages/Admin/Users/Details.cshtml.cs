using System.Security.Claims;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Admin.Users;

public sealed class DetailsModel(IUserDetailsService userDetailsService) : PageModel
{
    private const string UserNotFoundMessage = "User not found.";
    private const string RoleNotFoundMessage = "Role not found.";
    private const string DeleteConfirmationWord = "DELETE";

    private readonly IUserDetailsService _userDetailsService = userDetailsService;

    [BindProperty(SupportsGet = true)] public string Id { get; set; } = string.Empty;
    [BindProperty(SupportsGet = true)] public string Tab { get; set; } = DetailsTab.Overview;
    public UserDetailsModel Account { get; private set; } = default!;

    /// <summary>
    ///     The roles this user could still be given, in the order the service lists all
    ///     roles. Empty until the account loads.
    /// </summary>
    public IReadOnlyList<string> UnassignedRoles { get; private set; } = [];

    /// <summary>What was submitted, so a refused entry can be corrected instead of typed again.</summary>
    public string? SubmittedRole { get; private set; }

    /// <inheritdoc cref="SubmittedRole" />
    public UserClaim SubmittedClaim { get; private set; }

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public string? ErrorMessage { get; set; }
    [TempData] public string? WarningMessage { get; set; }
    [BindProperty] public string? DeleteConfirmation { get; set; }

    private string? CurrentUserId =>
        HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? HttpContext.User.FindFirstValue("sub");

    private UserId TargetUserId => UserId.Create(Id);
    private UserId? CurrentUser => CurrentUserId is { } id ? UserId.Create(id) : null;
    private UserActionContext Context => new(TargetUserId, CurrentUser);
    private bool HasUserId => !string.IsNullOrWhiteSpace(Id);

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) => ShowAsync(cancellationToken);

    public async Task<IActionResult> OnPostUnlockAsync(CancellationToken cancellationToken)
    {
        if (!HasUserId)
            return NotFound();

        UserUnlockResult result = await _userDetailsService.UnlockUserAsync(TargetUserId, cancellationToken);
        if (result.Status == UserUnlockStatus.NotFound)
            return NotFound();

        if (result.Status == UserUnlockStatus.Failed)
            ErrorMessage = UserUnlockMessages.FormatFailure(result);
        else
            StatusMessage = UserUnlockMessages.Success;

        return RedirectToUserTab(DetailsTab.Overview);
    }

    public Task<IActionResult> OnPostResetTwoFactorAsync(CancellationToken cancellationToken) =>
        ExecuteUserMutationAsync(DetailsTab.Overview,
            () => _userDetailsService.ResetTwoFactorAsync(Context, cancellationToken),
            r => (r.Success, r.ErrorMessage),
            _ => StatusMessage = "Two-factor sign-in was turned off and the user was signed out.");

    public async Task<IActionResult> OnPostAddRoleAsync(string? role, CancellationToken cancellationToken)
    {
        if (!HasUserId)
            return NotFound();

        if (string.IsNullOrWhiteSpace(role))
            return await ShowFieldErrorAsync(DetailsTab.Roles, nameof(role), "Select a role to assign.", cancellationToken);

        SubmittedRole = role;
        RoleChangeResult result = await _userDetailsService.AddRoleAsync(TargetUserId, role, cancellationToken);
        if (!result.Success)
            return result.ErrorMessage is UserNotFoundMessage or RoleNotFoundMessage
                ? NotFound()
                : await ShowFieldErrorAsync(DetailsTab.Roles, nameof(role), result.ErrorMessage, cancellationToken);

        StatusMessage = $"Role '{role}' added.";
        return RedirectToUserTab(DetailsTab.Roles);
    }

    public Task<IActionResult> OnPostRemoveRoleAsync(string role, CancellationToken cancellationToken) =>
        ExecuteUserMutationAsync(DetailsTab.Roles,
            () => _userDetailsService.RemoveRoleAsync(TargetUserId, role, cancellationToken),
            r => (r.Success, r.ErrorMessage),
            _ => StatusMessage = $"Role '{role}' removed.");

    public async Task<IActionResult> OnPostAddClaimAsync(string? claimType, string? claimValue,
        CancellationToken cancellationToken)
    {
        if (!HasUserId)
            return NotFound();

        SubmittedClaim = new UserClaim(claimType ?? string.Empty, claimValue ?? string.Empty);
        ClaimChangeResult result = await _userDetailsService.AddClaimAsync(TargetUserId, SubmittedClaim, cancellationToken);
        if (!result.Success)
            return result.ErrorMessage == UserNotFoundMessage
                ? NotFound()
                : await ShowFieldErrorAsync(
                    DetailsTab.Claims,
                    result.Field == nameof(UserClaim.Value) ? nameof(claimValue) : nameof(claimType),
                    result.ErrorMessage,
                    cancellationToken);

        StatusMessage = "Claim added.";
        return RedirectToUserTab(DetailsTab.Claims);
    }

    public Task<IActionResult> OnPostRemoveClaimAsync(string claimType, string claimValue,
        CancellationToken cancellationToken) =>
        ExecuteUserMutationAsync(DetailsTab.Claims,
            () => _userDetailsService.RemoveClaimAsync(TargetUserId, new UserClaim(claimType, claimValue), cancellationToken),
            r => (r.Success, r.ErrorMessage),
            _ => StatusMessage = "Claim removed.");

    public Task<IActionResult> OnPostRevokeUserAccessAsync(CancellationToken cancellationToken) =>
        ExecuteUserMutationAsync(DetailsTab.Access,
            () => _userDetailsService.RevokeUserAccessAsync(Context, cancellationToken),
            r => (r.Success, r.ErrorMessage),
            r =>
            {
                StatusMessage = r.RevokedGrantCount == 0
                    ? "Access was revoked. No persisted grants were present."
                    : $"Access was revoked and {r.RevokedGrantCount} persisted grant(s) were removed.";
                WarningMessage = r.WarningMessage;
            });

    public Task<IActionResult> OnPostSuspendAsync(CancellationToken cancellationToken) =>
        ExecuteUserMutationAsync(DetailsTab.Danger,
            () => _userDetailsService.SuspendUserAsync(Context, cancellationToken),
            r => (r.Success, r.ErrorMessage),
            _ => StatusMessage = "User account has been suspended indefinitely.");

    public async Task<IActionResult> OnPostDeleteAsync(CancellationToken cancellationToken)
    {
        if (!HasUserId)
            return NotFound();

        if (!string.Equals(DeleteConfirmation?.Trim(), DeleteConfirmationWord, StringComparison.Ordinal))
        {
            ErrorMessage = "Type DELETE exactly to confirm permanent deletion.";
            return RedirectToUserTab(DetailsTab.Danger);
        }

        UserActionResult result = await _userDetailsService.DeleteUserAsync(Context, cancellationToken);
        if (!result.Success)
        {
            if (result.ErrorMessage == UserNotFoundMessage)
                return NotFound();
            ErrorMessage = result.ErrorMessage;
            return RedirectToUserTab(DetailsTab.Danger);
        }

        StatusMessage = "User account was successfully deleted.";
        WarningMessage = result.WarningMessage;
        return RedirectToPage("./Index");
    }

    private async Task<IActionResult> ShowAsync(CancellationToken cancellationToken)
    {
        if (!HasUserId)
            return NotFound();

        UserDetailsModel? user = await _userDetailsService.GetUserDetailsAsync(Context, cancellationToken);
        if (user is null)
            return NotFound();

        Account = user;
        UnassignedRoles = user.AllRoles.Except(user.AssignedRoles).ToList();
        return Page();
    }

    /// <summary>Shows the page again with the message at the input, which a redirect would lose.</summary>
    private Task<IActionResult> ShowFieldErrorAsync(
        string tab, string field, string? message, CancellationToken cancellationToken)
    {
        Tab = tab;
        ModelState.AddModelError(field, message ?? "This change could not be made.");
        return ShowAsync(cancellationToken);
    }

    private async Task<IActionResult> ExecuteUserMutationAsync<TResult>(
        string tab,
        Func<Task<TResult>> action,
        Func<TResult, (bool Success, string? ErrorMessage)> getOutcome,
        Action<TResult> onSuccess)
    {
        if (!HasUserId)
            return NotFound();

        TResult result = await action();
        (bool success, string? errorMessage) = getOutcome(result);
        if (!success)
        {
            if (errorMessage == UserNotFoundMessage)
                return NotFound();

            ErrorMessage = errorMessage;
        }
        else
            onSuccess(result);

        return RedirectToUserTab(tab);
    }

    private RedirectToPageResult RedirectToUserTab(string tab) =>
        RedirectToPage(new { id = Id, tab });

    private static class DetailsTab
    {
        public const string Overview = "overview";
        public const string Roles = "roles";
        public const string Claims = "claims";
        public const string Access = "access";
        public const string Danger = "danger";
    }
}

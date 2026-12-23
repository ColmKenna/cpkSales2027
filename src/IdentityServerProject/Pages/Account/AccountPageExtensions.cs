using System.Buffers.Text;
using System.Text;
using Duende.IdentityServer.Services;
using IdentityServerProject.Data;
using IdentityServerProject.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Account;

internal static class AccountPageExtensions
{
    /// <summary>
    ///     Continues to <paramref name="returnUrl" /> when it belongs to this site or to a sign-in request
    ///     from a registered client, and otherwise to the home page.
    /// </summary>
    public static IActionResult RedirectAfterSignIn(
        this PageModel page,
        IIdentityServerInteractionService interaction,
        string? returnUrl) =>
        new RedirectResult(
            returnUrl is not null && (interaction.IsValidReturnUrl(returnUrl) || page.Url.IsLocalUrl(returnUrl))
                ? returnUrl
                : "~/");

    /// <summary>Builds a full address for use in an email.</summary>
    public static string AbsolutePageUrl(this PageModel page, string pageName, object? values = null) =>
        page.Url.Page(pageName, pageHandler: null, values, page.Request.Scheme)
        ?? throw new InvalidOperationException($"No address could be built for the page '{pageName}'.");

    public static async Task<IReadOnlyList<AuthenticationScheme>> GetExternalProvidersAsync(
        this SignInManager<ApplicationUser> signInManager) =>
        (await signInManager.GetExternalAuthenticationSchemesAsync()).ToList();

    /// <summary>Sends the user to sign in with an outside provider, and then back to the callback address.</summary>
    /// <param name="page">The page that the user started from.</param>
    /// <param name="signInManager">Knows the offered providers.</param>
    /// <param name="provider">The provider that the form posted. Refused when it is not offered.</param>
    /// <param name="callbackUrl">Must call <see cref="TakeExternalLoginAsync" /> with the same user ID.</param>
    /// <param name="userId">Set when linking, so the link cannot be completed in someone else's session.</param>
    public static async Task<IActionResult> ChallengeExternalProviderAsync(
        this PageModel page,
        SignInManager<ApplicationUser> signInManager,
        string? provider,
        string? callbackUrl,
        string? userId = null)
    {
        if (!(await signInManager.GetExternalProvidersAsync()).Any(scheme => scheme.Name == provider))
            return page.BadRequest();

        // Clears the result of an earlier attempt that was not finished.
        await page.HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);

        return page.Challenge(
            signInManager.ConfigureExternalAuthenticationProperties(provider, callbackUrl, userId),
            provider!);
    }

    /// <summary>Reads what the provider sent back, and clears it so it cannot be used again.</summary>
    /// <returns>Null when the provider did not sign the user in, or the attempt was for another user.</returns>
    public static async Task<ExternalLoginInfo?> TakeExternalLoginAsync(
        this PageModel page, SignInManager<ApplicationUser> signInManager, string? userId = null)
    {
        ExternalLoginInfo? login = await signInManager.GetExternalLoginInfoAsync(userId);
        await page.HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        return login;
    }

    /// <summary>
    ///     Keeps the current browser signed in after a change that rotates the user's security stamp. Every
    ///     other session is signed out.
    /// </summary>
    public static async Task RefreshCurrentSessionAsync(
        this SignInManager<ApplicationUser> signInManager,
        ISecurityStampCacheInvalidator stampCache,
        ApplicationUser user,
        CancellationToken cancellationToken)
    {
        await stampCache.InvalidateUserAsync(user.Id, cancellationToken);
        await signInManager.RefreshSignInAsync(user);
    }

    /// <summary>Identity tokens contain characters that email programs and browsers can alter in a link.</summary>
    public static string EncodeToken(string token) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(token));

    /// <returns>The token, or an empty string that Identity then rejects as invalid.</returns>
    public static string DecodeToken(string? encoded)
    {
        try
        {
            return Encoding.UTF8.GetString(Base64Url.DecodeFromChars(encoded));
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    /// <summary>Throws when an Identity change that has no user input to correct did not succeed.</summary>
    public static void EnsureSucceeded(this IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(
                "The account change failed: " + Describe(result.Errors));
    }

    /// <summary>Joins the messages, because a page shows only the first error for each input.</summary>
    public static string Describe(IEnumerable<IdentityError> errors) =>
        string.Join(" ", errors.Select(error => error.Description));
}

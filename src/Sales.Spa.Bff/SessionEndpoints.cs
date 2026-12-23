using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace Sales.Spa.Bff;

/// <summary>
///     Lets the browser app read the session, sign in and sign out.
/// </summary>
internal static class SessionEndpoints
{
    public static void MapSessionEndpoints(this WebApplication app)
    {
        app.MapGet("/bff/user", GetUser).AllowAnonymous();
        app.MapGet("/bff/login", Login).AllowAnonymous();
        app.MapPost("/bff/logout", LogoutAsync).AllowAnonymous();
    }

    private static IResult GetUser(HttpContext httpContext, IAntiforgery antiforgery)
    {
        AntiforgeryTokenSet tokens = antiforgery.GetAndStoreTokens(httpContext);
        httpContext.Response.Headers.CacheControl = "no-store";

        ClaimsPrincipal user = httpContext.User;
        bool isAuthenticated = user.Identity?.IsAuthenticated == true;
        string? sub = isAuthenticated
            ? user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier)
            : null;
        string? name = isAuthenticated
            ? user.FindFirstValue("name") ?? user.Identity?.Name
            : null;
        string[] roles = isAuthenticated
            ? user.FindAll("role").Select(c => c.Value).Distinct(StringComparer.Ordinal).ToArray()
            : [];

        return Results.Ok(new
        {
            isAuthenticated,
            sub,
            name,
            roles,
            loginUrl = "/bff/login",
            logoutUrl = "/bff/logout",
            csrfToken = tokens.RequestToken
        });
    }

    private static IResult Login(string? returnUrl)
    {
        string safeReturnUrl = LocalUrlValidator.IsSafeLocalUrl(returnUrl) ? returnUrl! : "/";
        return Results.Challenge(
            new AuthenticationProperties { RedirectUri = safeReturnUrl },
            [OpenIdConnectDefaults.AuthenticationScheme]);
    }

    private static async Task<IResult> LogoutAsync(HttpContext httpContext, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(httpContext);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.Problem(
                title: "Invalid antiforgery token.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        return Results.SignOut(
            new AuthenticationProperties { RedirectUri = "/" },
            [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]);
    }
}

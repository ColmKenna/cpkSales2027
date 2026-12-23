using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;

namespace Sales.Api.Auth;

/// <summary>
///     Reports and enforces the caller's current staff roles.
/// </summary>
internal static class StaffAuthorization
{
    public static async Task<IResult> GetAccessAsync(HttpContext context, StaffRoleClient client)
    {
        StaffRoleResult result = await ReadCallerRolesAsync(context, client);
        return result.IsConfirmed ? Results.Ok(result.Roles) : Results.StatusCode(result.StatusCode);
    }

    public static RouteGroupBuilder RequireStaffRole(this RouteGroupBuilder group, string role) =>
        group.AddEndpointFilter(async (invocation, next) =>
        {
            HttpContext context = invocation.HttpContext;
            StaffRoleResult result = await ReadCallerRolesAsync(
                context, context.RequestServices.GetRequiredService<StaffRoleClient>());
            if (!result.IsConfirmed)
                return Results.StatusCode(result.StatusCode);

            context.Response.Headers[StaffRoles.HeaderName] = string.Join(',', result.Roles);
            return result.Roles.Contains(role, StringComparer.Ordinal) ? await next(invocation) : Results.Forbid();
        });

    private static async Task<StaffRoleResult> ReadCallerRolesAsync(HttpContext context, StaffRoleClient client)
    {
        // Access can be removed at any time, so no response that depends on it may be stored.
        context.Response.Headers.CacheControl = "no-store";

        string? subject = context.User.FindFirstValue("sub");
        string? accessToken = await context.GetTokenAsync("access_token");
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(accessToken))
            return StaffRoleResult.Refused(StatusCodes.Status401Unauthorized);

        return await client.GetRolesAsync(subject, accessToken, context.RequestAborted);
    }
}

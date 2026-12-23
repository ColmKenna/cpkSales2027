using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Polly;

namespace Sales.Api.Auth;

internal sealed class StaffRoleClient(HttpClient client)
{
    private sealed record Membership(string Sub, string[] Roles);

    public static async Task<IResult> GetAccessAsync(HttpContext context, StaffRoleClient directory)
    {
        (int status, string[] roles) = await directory.ReadAsync(context);
        return status == StatusCodes.Status200OK ? Results.Ok(roles) : Results.StatusCode(status);
    }

    public async Task<(int Status, string[] Roles)> ReadAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        string? subject = context.User.FindFirstValue("sub");
        string? token = await context.GetTokenAsync("access_token");
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(token))
            return (StatusCodes.Status401Unauthorized, []);

        using var request = new HttpRequestMessage(HttpMethod.Get, "api/me/roles");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        CancellationToken cancellationToken = context.RequestAborted;
        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return ((int)response.StatusCode, []);
            if (!response.IsSuccessStatusCode)
                return (StatusCodes.Status503ServiceUnavailable, []);

            Membership? membership = await response.Content.ReadFromJsonAsync<Membership>(cancellationToken);
            if (membership?.Sub != subject || membership.Roles is null)
                return (StatusCodes.Status503ServiceUnavailable, []);

            string[] roles = membership.Roles
                .Where(role => role is StaffRoles.Rep or StaffRoles.Manager or StaffRoles.HeadOffice)
                .ToArray();
            return (StatusCodes.Status200OK, roles);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or ExecutionRejectedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (StatusCodes.Status503ServiceUnavailable, []);
        }
    }
}

internal static class StaffAuthorization
{
    public static RouteGroupBuilder RequireStaffRole(this RouteGroupBuilder group, string role) =>
        group.AddEndpointFilter(async (invocation, next) =>
        {
            HttpContext context = invocation.HttpContext;
            var directory = context.RequestServices.GetRequiredService<StaffRoleClient>();
            (int status, string[] roles) = await directory.ReadAsync(context);
            if (status != StatusCodes.Status200OK)
                return Results.StatusCode(status);

            return roles.Contains(role, StringComparer.Ordinal) ? await next(invocation) : Results.Forbid();
        });
}

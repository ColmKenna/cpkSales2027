using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Polly;

namespace Sales.Api.Auth;

/// <summary>
///     A user's current staff roles, or the HTTP status to answer with when they could not be confirmed.
/// </summary>
internal sealed record StaffRoleResult
{
    private StaffRoleResult(int statusCode, IReadOnlyList<string> roles)
    {
        StatusCode = statusCode;
        Roles = roles;
    }

    public static StaffRoleResult Unavailable { get; } = Refused(StatusCodes.Status503ServiceUnavailable);

    public int StatusCode { get; }
    public IReadOnlyList<string> Roles { get; }
    public bool IsConfirmed => StatusCode == StatusCodes.Status200OK;

    public static StaffRoleResult Confirmed(IReadOnlyList<string> roles) => new(StatusCodes.Status200OK, roles);
    public static StaffRoleResult Refused(int statusCode) => new(statusCode, []);
}

/// <summary>
///     Asks the identity server which staff roles a user holds now, rather than when their token was issued.
/// </summary>
internal sealed class StaffRoleClient(HttpClient client, ILogger<StaffRoleClient> logger)
{
    private sealed record Membership(string Sub, string[] Roles);

    public async Task<StaffRoleResult> GetRolesAsync(
        string subject, string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/me/roles");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return StaffRoleResult.Refused((int)response.StatusCode);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("The identity server answered a staff role check with HTTP {StatusCode}.",
                    (int)response.StatusCode);
                return StaffRoleResult.Unavailable;
            }

            return ReadMembership(subject, await response.Content.ReadFromJsonAsync<Membership>(cancellationToken));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or ExecutionRejectedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning(ex, "A staff role check with the identity server failed.");
            return StaffRoleResult.Unavailable;
        }
    }

    private StaffRoleResult ReadMembership(string subject, Membership? membership)
    {
        // A reply about anyone else must never grant access.
        if (membership?.Sub != subject || membership.Roles is null)
        {
            logger.LogError("The identity server answered a staff role check without the roles of the user asked about.");
            return StaffRoleResult.Unavailable;
        }

        return StaffRoleResult.Confirmed(
            membership.Roles.Where(role => StaffRoles.All.Contains(role, StringComparer.Ordinal)).ToArray());
    }
}

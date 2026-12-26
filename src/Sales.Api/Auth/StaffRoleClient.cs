using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Polly;

namespace Sales.Api.Auth;

/// <summary>
///     A user's current staff roles, or the HTTP status to answer with when they could not be confirmed.
/// </summary>
internal sealed record StaffRoleResult
{
    private StaffRoleResult(int statusCode, IReadOnlyList<string> roles, StaffMember? member = null)
    {
        StatusCode = statusCode;
        Roles = roles;
        Member = member;
    }

    public static StaffRoleResult Unavailable { get; } = Refused(StatusCodes.Status503ServiceUnavailable);

    public int StatusCode { get; }
    public IReadOnlyList<string> Roles { get; }

    /// <summary>Who the user is. Null when their roles could not be confirmed.</summary>
    public StaffMember? Member { get; }

    public bool IsConfirmed => StatusCode == StatusCodes.Status200OK;

    public static StaffRoleResult Confirmed(IReadOnlyList<string> roles, StaffMember member) =>
        new(StatusCodes.Status200OK, roles, member);

    public static StaffRoleResult Refused(int statusCode) => new(statusCode, []);
}

/// <summary>A person in a staff role. The name is their email address when the account has no full name.</summary>
internal sealed record StaffMember(string Id, string Name, string? Email);

/// <summary>
///     Asks the identity server which staff roles a user holds now, rather than when their token was issued,
///     and who is in a role.
/// </summary>
internal sealed class StaffRoleClient(HttpClient client, ILogger<StaffRoleClient> logger)
{
    private sealed record Membership(string Sub, string? Name, string? Email, string[] Roles);

    private sealed record Member(string? Sub, string? Name, string? Email);

    /// <summary>
    ///     Lists the people who can sign in and are in the role now, on behalf of a caller who may read it.
    ///     Returns null when the list cannot be read.
    /// </summary>
    public async Task<IReadOnlyList<StaffMember>?> GetMembersAsync(
        string role, string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, QueryHelpers.AddQueryString("api/role-members", "role", role));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "The identity server answered a request for the members of {Role} with HTTP {StatusCode}. " +
                    "Its RoleDirectories setting decides who may read them.", role, (int)response.StatusCode);
                return null;
            }

            Member[]? members = await response.Content.ReadFromJsonAsync<Member[]>(cancellationToken);
            return members?
                .Where(member => !string.IsNullOrWhiteSpace(member.Sub))
                .Select(member => new StaffMember(member.Sub!, NameOf(member.Sub!, member.Name, member.Email), member.Email))
                .ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or ExecutionRejectedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning(ex, "Reading the members of {Role} from the identity server failed.", role);
            return null;
        }
    }

    private static string NameOf(string id, string? name, string? email) =>
        !string.IsNullOrWhiteSpace(name) ? name.Trim() : email ?? id;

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
            membership.Roles.Where(role => StaffRoles.All.Contains(role, StringComparer.Ordinal)).ToArray(),
            new StaffMember(subject, NameOf(subject, membership.Name, membership.Email), membership.Email));
    }
}

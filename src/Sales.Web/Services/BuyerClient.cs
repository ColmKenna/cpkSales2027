using System.Net;

namespace Sales.Web.Services;

public sealed record BuyerLocation(int Id, string Name, string Town, int? ChainId, DateOnly? ClosedThrough);
public sealed record BuyerChain(int Id, string Name, int BranchCount, bool IsOrderStarted = false);
public sealed record BuyerAccount(int ContactId, string Name, BuyerLocation[] Locations, BuyerChain[] Chains);
internal sealed record InvitationStatus(bool Expired, bool RenewalRequested);
internal sealed record BuyerSession(string Secret);

/// <param name="Value">Null when the request was refused.</param>
internal readonly record struct BuyerReply<T>(T? Value, HttpStatusCode Status) where T : class;

public sealed class BuyerClient(HttpClient client)
{
    internal const string Cookie = "__Host-Ordering";
    private const string Root = "/api/v1/customer/";

    internal async Task<T?> SendAsync<T>(HttpContext context, string path, object? body = null)
        where T : class
    {
        BuyerReply<T> reply = await CallAsync<T>(context, path, body);
        if (reply.Status == HttpStatusCode.TooManyRequests)
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        return reply.Value;
    }

    /// <summary>Sends a request as <see cref="SendAsync" /> does, and also says how it was refused.</summary>
    internal async Task<BuyerReply<T>> CallAsync<T>(HttpContext context, string path, object? body = null)
        where T : class
    {
        using HttpRequestMessage request = BuildRequest(context, path, body);
        CancellationToken token = context.RequestAborted;
        using HttpResponseMessage response = await client.SendAsync(request, token);
        return new BuyerReply<T>(
            response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<T>(token) : null,
            response.StatusCode);
    }

    internal async Task<HttpStatusCode> StartAsync(HttpContext context, string path, object credentials)
    {
        BuyerReply<BuyerSession> reply = await CallAsync<BuyerSession>(context, path, credentials);
        if (reply.Value is not { } session)
            return reply.Status;
        SetSessionCookie(context, session.Secret);
        return reply.Status;
    }

    internal async Task<BuyerReply<InvitationStatus>> AcceptInvitationAsync(HttpContext context, object credentials)
    {
        using HttpRequestMessage request = BuildRequest(context, "invitation/accept", credentials);
        CancellationToken token = context.RequestAborted;
        using HttpResponseMessage response = await client.SendAsync(request, token);
        if (response.IsSuccessStatusCode && await response.Content.ReadFromJsonAsync<BuyerSession>(token) is { } session)
        {
            SetSessionCookie(context, session.Secret);
            return new BuyerReply<InvitationStatus>(null, response.StatusCode);
        }

        InvitationStatus? status = response.StatusCode == HttpStatusCode.BadRequest
            ? await response.Content.ReadFromJsonAsync<InvitationStatus>(token)
            : null;
        return new BuyerReply<InvitationStatus>(status, response.StatusCode);
    }

    private static HttpRequestMessage BuildRequest(HttpContext context, string path, object? body)
    {
        var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, Root + path);
        if (body != null)
            request.Content = JsonContent.Create(body);
        if (context.Request.Cookies[Cookie] is { Length: 64 } secret && secret.All(char.IsAsciiHexDigit))
            request.Headers.Add("X-Customer-Session", secret);
        if (context.Connection.RemoteIpAddress is { } remoteIp)
        {
            IPAddress clientIp = remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp;
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", clientIp.ToString());
        }
        return request;
    }

    private static void SetSessionCookie(HttpContext context, string secret) =>
        context.Response.Cookies.Append(Cookie, secret, new CookieOptions
        {
            HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = TimeSpan.FromHours(12)
        });
}

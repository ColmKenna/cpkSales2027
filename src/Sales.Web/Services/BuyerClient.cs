namespace Sales.Web.Services;

public sealed record BuyerLocation(int Id, string Name, string Town, int? ChainId, DateOnly? ClosedThrough);
public sealed record BuyerChain(int Id, string Name, int BranchCount);
public sealed record BuyerAccount(int ContactId, string Name, BuyerLocation[] Locations, BuyerChain[] Chains);
internal sealed record InvitationStatus(bool Expired, bool RenewalRequested);
internal sealed record BuyerSession(string Secret);

public sealed class BuyerClient(HttpClient client)
{
    internal const string Cookie = "__Host-Ordering";
    private const string Root = "/api/v1/customer/";

    internal async Task<T?> SendAsync<T>(HttpContext context, string path, object? body = null)
        where T : class
    {
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, Root + path);
        if (body != null)
            request.Content = JsonContent.Create(body);
        if (context.Request.Cookies[Cookie] is { Length: 64 } secret && secret.All(char.IsAsciiHexDigit))
            request.Headers.Add("X-Customer-Session", secret);
        using var response = await client.SendAsync(request, context.RequestAborted);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<T>(context.RequestAborted);
    }

    internal async Task<bool> StartAsync(HttpContext context, string path, object credentials)
    {
        var session = await SendAsync<BuyerSession>(context, path, credentials);
        if (session == null)
            return false;
        context.Response.Cookies.Append(Cookie, session.Secret, new CookieOptions
        {
            HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = TimeSpan.FromHours(12)
        });
        return true;
    }
}

using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Web;
using Sales.Web.Services;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class CustomerLoginLimitTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task LoginAndInvitationPostsShareAClientLimitButPageLoadsRemainAvailable()
    {
        using HttpClient browser = site.Browser();
        const string login = "/customer/sign-in";
        const string invite = "/customer/invitation/1";
        string form = await ReadAsync(browser, login);
        string invitation = await ReadAsync(browser, invite);
        for (int i = 0; i < 24; i++)
            await AssertStatusAsync(HttpStatusCode.OK, PostAsync(browser, invite, invitation, ("Code", "invalid")));

        await AssertStatusAsync(HttpStatusCode.TooManyRequests, PostAsync(browser, login, form, ("contactId", "1")));
        await AssertStatusAsync(HttpStatusCode.TooManyRequests, PostAsync(browser, invite, invitation, ("Code", "invalid")));
        await AssertStatusAsync(HttpStatusCode.OK, browser.GetAsync(login));
    }

    [Fact]
    public async Task DistinctClientIpsDoNotExhaustAnotherCustomersSignInQuota()
    {
        await using var proxied = new ProxiedSite(webTrustedProxy: "10.0.0.1", apiTrustedProxy: "10.0.0.2");
        (int contactId, string password) = await proxied.CreateActiveBuyerAsync();

        // Five distinct client IPs each send 24 sign-in POSTs (120 total API calls),
        // which previously exhausted Sales.Api's shared 120-request bucket.
        for (int client = 1; client <= 5; client++)
        {
            using HttpClient attacker = proxied.Browser(socketIp: "10.0.0.1", forwardedFor: $"198.51.100.{client}");
            string form = await ReadAsync(attacker, "/customer/sign-in");
            for (int attempt = 0; attempt < 24; attempt++)
                await AssertStatusAsync(HttpStatusCode.OK,
                    PostAsync(attacker, "/customer/sign-in", form, ("contactId", "999999"), ("password", "Wrong password 123")));

            await AssertStatusAsync(HttpStatusCode.TooManyRequests,
                PostAsync(attacker, "/customer/sign-in", form, ("contactId", "999999"), ("password", "Wrong password 123")));
        }

        // A sixth distinct customer IP must still be able to sign in without hitting HTTP 429.
        using HttpClient customer = proxied.Browser(socketIp: "10.0.0.1", forwardedFor: "198.51.100.6");
        string customerForm = await ReadAsync(customer, "/customer/sign-in");
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(customer, "/customer/sign-in", customerForm, ("contactId", contactId.ToString()), ("password", password)));
    }

    [Fact]
    public async Task SpoofedForwardedForFromUntrustedCallersIsIgnored()
    {
        await using var proxied = new ProxiedSite(webTrustedProxy: "10.0.0.1", apiTrustedProxy: "10.0.0.2");

        // Untrusted caller directly hitting Sales.Web rotates X-Forwarded-For on every POST.
        using HttpClient webSpoofer = proxied.Browser(socketIp: "203.0.113.50");
        string form = await ReadAsync(webSpoofer, "/customer/sign-in");
        for (int attempt = 1; attempt <= 24; attempt++)
        {
            webSpoofer.DefaultRequestHeaders.Remove("X-Forwarded-For");
            webSpoofer.DefaultRequestHeaders.TryAddWithoutValidation("X-Forwarded-For", $"192.0.2.{attempt}");
            await AssertStatusAsync(HttpStatusCode.OK,
                PostAsync(webSpoofer, "/customer/sign-in", form, ("contactId", "1"), ("password", "Wrong password 123")));
        }

        webSpoofer.DefaultRequestHeaders.Remove("X-Forwarded-For");
        webSpoofer.DefaultRequestHeaders.TryAddWithoutValidation("X-Forwarded-For", "192.0.2.250");
        await AssertStatusAsync(HttpStatusCode.TooManyRequests,
            PostAsync(webSpoofer, "/customer/sign-in", form, ("contactId", "1"), ("password", "Wrong password 123")));

        // Untrusted caller directly hitting Sales.Api rotates X-Forwarded-For on every POST.
        using HttpClient apiSpoofer = proxied.Api(socketIp: "203.0.113.60");
        for (int attempt = 1; attempt <= 120; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customer/sign-in")
            {
                Content = JsonContent.Create(new { contactId = 1, password = "short" })
            };
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", $"198.18.0.{attempt}");
            await AssertStatusAsync(HttpStatusCode.Unauthorized, apiSpoofer.SendAsync(request));
        }

        using var blocked = new HttpRequestMessage(HttpMethod.Post, "/api/v1/customer/sign-in")
        {
            Content = JsonContent.Create(new { contactId = 1, password = "short" })
        };
        blocked.Headers.TryAddWithoutValidation("X-Forwarded-For", "198.18.1.1");
        await AssertStatusAsync(HttpStatusCode.TooManyRequests, apiSpoofer.SendAsync(blocked));
    }

    [Fact]
    public async Task UnconfiguredForwardedHeadersIgnoresSpoofedHeaderAndFallsBackToSocketIp()
    {
        await using var unconfigured = new ProxiedSite(webTrustedProxy: null, apiTrustedProxy: null);
        using HttpClient browser = unconfigured.Browser(socketIp: "127.0.0.1");
        string form = await ReadAsync(browser, "/customer/sign-in");
        for (int attempt = 1; attempt <= 24; attempt++)
        {
            browser.DefaultRequestHeaders.Remove("X-Forwarded-For");
            browser.DefaultRequestHeaders.TryAddWithoutValidation("X-Forwarded-For", $"192.0.2.{attempt}");
            await AssertStatusAsync(HttpStatusCode.OK,
                PostAsync(browser, "/customer/sign-in", form, ("contactId", "1"), ("password", "Wrong password 123")));
        }

        browser.DefaultRequestHeaders.Remove("X-Forwarded-For");
        browser.DefaultRequestHeaders.TryAddWithoutValidation("X-Forwarded-For", "192.0.2.250");
        await AssertStatusAsync(HttpStatusCode.TooManyRequests,
            PostAsync(browser, "/customer/sign-in", form, ("contactId", "1"), ("password", "Wrong password 123")));
    }

    [Theory]
    [InlineData("10.0.0.1", HttpStatusCode.OK)]
    [InlineData("203.0.113.50", HttpStatusCode.TemporaryRedirect)]
    public async Task Should_BelieveThatTheVisitorUsedHttps_When_AListedProxySaysSo(string sender, HttpStatusCode expected)
    {
        await using var proxied = new ProxiedSite(webTrustedProxy: "10.0.0.1", apiTrustedProxy: null);
        using HttpClient browser = proxied.PlainHttp(socketIp: sender);
        browser.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");

        await AssertStatusAsync(expected, browser.GetAsync("/customer/sign-in"));
    }

    [Fact]
    public async Task Should_KeepTheHostsOwnProxySwitch_When_NoProxyIsListed()
    {
        await using var proxied = new ProxiedSite(webTrustedProxy: null, apiTrustedProxy: null, trustsEveryProxy: true);
        // The host reads the headers before the site's own steps, so a made-up socket address would undo them.
        using HttpClient browser = proxied.PlainHttp(socketIp: null);
        browser.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");

        await AssertStatusAsync(HttpStatusCode.OK, browser.GetAsync("/customer/sign-in"));

        // The proxy adds the visitor's address last. What the visitor wrote before it does not count.
        for (int attempt = 1; attempt <= 24; attempt++)
            await AssertStatusAsync(HttpStatusCode.BadRequest, SignInFromAsync($"192.0.2.{attempt}, 198.51.100.1"));
        await AssertStatusAsync(HttpStatusCode.TooManyRequests, SignInFromAsync("192.0.2.250, 198.51.100.1"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, SignInFromAsync("198.51.100.2"));

        // Without the form's token the page refuses it, which shows that the limit let it through.
        async Task<HttpResponseMessage> SignInFromAsync(string forwardedFor)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/customer/sign-in");
            request.Headers.Add("X-Forwarded-For", forwardedFor);
            return await browser.SendAsync(request);
        }
    }

    [Theory]
    [InlineData("KnownProxies", "proxy.example.com")]
    [InlineData("KnownNetworks", "10.0.0.0/99")]
    public void Should_NotStart_When_AListedProxyIsNotAnAddress(string setting, string value)
    {
        using WebApplicationFactory<SalesWebEntryPoint> web = new WebApplicationFactory<SalesWebEntryPoint>()
            .WithWebHostBuilder(builder => builder.UseEnvironment("Development")
                .UseSetting("Auth:ClientSecret", "test-secret")
                .UseSetting($"ForwardedHeaders:{setting}:0", value));

        var refusal = Assert.Throws<InvalidOperationException>(() => web.CreateClient());

        Assert.Contains($"ForwardedHeaders:{setting}", refusal.Message);
        Assert.Contains(value, refusal.Message);
    }

    [Fact]
    public async Task FailedInvitationAcceptIssuesOnlyOneApiRequest()
    {
        await using var proxied = new ProxiedSite(webTrustedProxy: "10.0.0.1", apiTrustedProxy: "10.0.0.2");
        (string activePath, string activeCode) = await proxied.CreateInvitationAsync(expired: false);
        (string expiredPath, string expiredCode) = await proxied.CreateInvitationAsync(expired: true);

        using HttpClient browser = proxied.Browser(socketIp: "10.0.0.1", forwardedFor: "198.51.100.20");
        string activeHtml = await ReadAsync(browser, activePath);
        string expiredHtml = await ReadAsync(browser, expiredPath);

        // 1. Short password on valid invitation: 1 API call (no fallback invitation/check).
        proxied.ClearApiCalls();
        string badPassword = await PostPageAsync(browser, activePath, activeHtml,
            ("Code", activeCode), ("operation", "accept"), ("password", "too-short"));
        Assert.Contains("Use 12 to 128 characters", badPassword);
        Assert.Equal(["/api/v1/customer/invitation/accept"], proxied.ApiCalls);

        // 2. Expired invitation on accept: 1 API call (no fallback invitation/check).
        proxied.ClearApiCalls();
        string expiredPage = await PostPageAsync(browser, expiredPath, expiredHtml,
            ("Code", expiredCode), ("operation", "accept"), ("password", "My long valid passphrase"));
        Assert.Contains("Request a new invitation", expiredPage);
        Assert.Equal(["/api/v1/customer/invitation/accept"], proxied.ApiCalls);

        // 3. Invalid code on accept: 1 API call (no fallback invitation/check).
        proxied.ClearApiCalls();
        string invalidPage = await PostPageAsync(browser, activePath, activeHtml,
            ("Code", "invalid"), ("operation", "accept"), ("password", "My long valid passphrase"));
        Assert.Contains("no longer available", invalidPage);
        Assert.Equal(["/api/v1/customer/invitation/accept"], proxied.ApiCalls);
    }

    [Fact]
    public async Task ApiRateLimitRejectionIsRenderedOnSignInAndInvitation()
    {
        await using var proxied = new ProxiedSite(webTrustedProxy: "10.0.0.1", apiTrustedProxy: "10.0.0.2");
        using HttpClient browser = proxied.Browser(socketIp: "10.0.0.1", forwardedFor: "198.51.100.30");
        string loginForm = await ReadAsync(browser, "/customer/sign-in");
        string inviteForm = await ReadAsync(browser, "/customer/invitation/1");

        proxied.ForceApiStatus = HttpStatusCode.TooManyRequests;

        using HttpResponseMessage loginResponse = await PostAsync(
            browser, "/customer/sign-in", loginForm, ("contactId", "1"), ("password", "My long valid passphrase"));
        Assert.Equal(HttpStatusCode.TooManyRequests, loginResponse.StatusCode);
        string loginBody = WebUtility.HtmlDecode(await loginResponse.Content.ReadAsStringAsync());
        Assert.Contains("Too many sign-in attempts", loginBody);
        Assert.DoesNotContain("Unable to sign in", loginBody);

        using HttpResponseMessage acceptResponse = await PostAsync(
            browser, "/customer/invitation/1", inviteForm, ("Code", "invalid"), ("operation", "accept"), ("password", "short"));
        Assert.Equal(HttpStatusCode.TooManyRequests, acceptResponse.StatusCode);
        string acceptBody = WebUtility.HtmlDecode(await acceptResponse.Content.ReadAsStringAsync());
        Assert.Contains("Too many attempts", acceptBody);
        Assert.DoesNotContain("no longer available", acceptBody);

        using HttpResponseMessage checkResponse = await PostAsync(
            browser, "/customer/invitation/1", inviteForm, ("Code", "invalid"));
        Assert.Equal(HttpStatusCode.TooManyRequests, checkResponse.StatusCode);
        string checkBody = WebUtility.HtmlDecode(await checkResponse.Content.ReadAsStringAsync());
        Assert.Contains("Too many attempts", checkBody);
        Assert.DoesNotContain("no longer available", checkBody);
    }

    private sealed class ProxiedSite : IAsyncDisposable
    {
        private const string SocketIpHeader = "X-Test-Remote-Ip";
        private static readonly Uri WebUri = new("https://localhost:7203");
        private readonly WebApplicationFactory<SalesApiEntryPoint> _api;
        private readonly WebApplicationFactory<SalesWebEntryPoint> _web;
        private readonly ConcurrentQueue<string> _apiCalls = new();

        public ProxiedSite(string? webTrustedProxy, string? apiTrustedProxy, bool trustsEveryProxy = false)
        {
            _api = new WebApplicationFactory<SalesApiEntryPoint>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development").UseSqliteOrderingDatabase();
                if (apiTrustedProxy is not null)
                    builder.UseSetting("ForwardedHeaders:KnownProxies:0", apiTrustedProxy);
                builder.ConfigureServices(services =>
                    services.AddSingleton<IStartupFilter>(new SocketIpStartupFilter(SocketIpHeader)));
            });

            _web = new WebApplicationFactory<SalesWebEntryPoint>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("Auth:ClientSecret", "test-secret");
                if (webTrustedProxy is not null)
                    builder.UseSetting("ForwardedHeaders:KnownProxies:0", webTrustedProxy);
                // What ASPNETCORE_FORWARDEDHEADERS_ENABLED=true sets.
                if (trustsEveryProxy)
                    builder.UseSetting("ForwardedHeaders_Enabled", "true");
                builder.UseSetting("https_port", "443");
                builder.ConfigureServices(services =>
                    services.AddSingleton<IStartupFilter>(new SocketIpStartupFilter(SocketIpHeader)));
                builder.ConfigureServices(services =>
                    services.AddHttpClient<BuyerClient>(client => client.BaseAddress = new Uri("https://localhost"))
                        .ConfigurePrimaryHttpMessageHandler(() => new RecordingApiHandler(
                            this, _api.Server.CreateHandler(), apiTrustedProxy ?? "127.0.0.1")));
            });
        }

        public HttpStatusCode? ForceApiStatus { get; set; }
        public string[] ApiCalls => [.. _apiCalls];
        public void ClearApiCalls() => _apiCalls.Clear();

        public HttpClient Browser(string socketIp, string? forwardedFor = null)
        {
            HttpClient client = _web.CreateDefaultClient(WebUri, new CookieContainerHandler(new CookieContainer()));
            client.DefaultRequestHeaders.Add(SocketIpHeader, socketIp);
            if (forwardedFor is not null)
                client.DefaultRequestHeaders.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
            return client;
        }

        /// <summary>A sender that reaches the website without HTTPS, as a proxy does that ends it.</summary>
        public HttpClient PlainHttp(string? socketIp)
        {
            HttpClient client = _web.CreateDefaultClient(new Uri("http://localhost"));
            if (socketIp is not null)
                client.DefaultRequestHeaders.Add(SocketIpHeader, socketIp);
            return client;
        }

        public HttpClient Api(string socketIp)
        {
            HttpClient client = _api.CreateDefaultClient(new Uri("https://localhost"));
            client.DefaultRequestHeaders.Add(SocketIpHeader, socketIp);
            return client;
        }

        public async Task<(string Path, string Code)> CreateInvitationAsync(bool expired)
        {
            await using var scope = _api.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            int location = await EnsureLocationAsync(db);
            int customer = await db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
            int contactId = (await new ContactStore(db).AddAsync(customer, location, $"Buyer {Guid.NewGuid():N}")).Contact!.Id;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var account = new CustomerAccess
            {
                ContactId = contactId,
                LocationId = location,
                Email = "buyer@example.org",
                RequestedBy = "manager",
                RequestedAtUtc = now,
                EmailSent = true
            };
            string[] parts = OrderingInvitations.Prepare(account, now).Split("#code=");
            if (expired)
                account.ExpiresAtUtc = now.AddMinutes(-1);
            db.CustomerAccesses.Add(account);
            await db.SaveChangesAsync();
            return (parts[0], parts[1]);
        }

        public async Task<(int ContactId, string Password)> CreateActiveBuyerAsync()
        {
            const string password = "A sufficiently long password";
            (string path, string code) = await CreateInvitationAsync(expired: false);
            int contactId = int.Parse(path.Split('/')[^1]);
            using HttpClient setup = Browser(socketIp: "10.0.0.1", forwardedFor: "198.51.100.250");
            string entry = await ReadAsync(setup, path);
            await AssertStatusAsync(HttpStatusCode.Redirect,
                PostAsync(setup, path, entry, ("Code", code), ("operation", "accept"), ("password", password)));
            return (contactId, password);
        }

        private static async Task<int> EnsureLocationAsync(OrderingDbContext db)
        {
            int existing = await db.Locations.Select(l => l.Id).FirstOrDefaultAsync();
            if (existing != 0)
                return existing;
            string unique = Guid.NewGuid().ToString("N");
            var geography = new GeographyStore(db);
            int region = (await geography.AddAsync($"Region {unique}", null, null)).Place!.Id;
            int county = (await geography.AddAsync("Dublin", region, null)).Place!.Id;
            int town = (await geography.AddAsync("Dublin", region, county)).Place!.Id;
            var customers = new CustomerStore(db);
            int customer = (await customers.AddAsync($"Customer {unique}"))!.Id;
            return (await customers.AddLocationAsync(customer, "Main Shop", town)).Location!.Id;
        }

        public async ValueTask DisposeAsync()
        {
            await _web.DisposeAsync();
            await _api.DisposeAsync();
        }

        private sealed class SocketIpStartupFilter(string headerName) : IStartupFilter
        {
            public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
            {
                app.Use((context, middlewareNext) =>
                {
                    if (context.Request.Headers.TryGetValue(headerName, out var values) &&
                        IPAddress.TryParse(values.ToString(), out IPAddress? ip))
                        context.Connection.RemoteIpAddress = ip;
                    return middlewareNext();
                });
                next(app);
            };
        }

        private sealed class RecordingApiHandler(ProxiedSite site, HttpMessageHandler inner, string webSocketIp)
            : DelegatingHandler(inner)
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                site._apiCalls.Enqueue(request.RequestUri?.AbsolutePath ?? string.Empty);
                if (site.ForceApiStatus is { } forced)
                    return Task.FromResult(new HttpResponseMessage(forced));
                request.Headers.Remove(SocketIpHeader);
                request.Headers.Add(SocketIpHeader, webSocketIp);
                return base.SendAsync(request, cancellationToken);
            }
        }
    }
}

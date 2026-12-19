using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sales.Spa.Bff;
using Yarp.ReverseProxy.Forwarder;

namespace Sales.Platform.IntegrationTests;

public sealed class SalesSpaBffIntegrationTests
{
    private static WebApplicationFactory<SalesSpaBffEntryPoint> CreateBffFactory() =>
        new WebApplicationFactory<SalesSpaBffEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("SpaDevServer:Enabled", "false");
            builder.UseSetting("Auth:Authority", "https://localhost:7201");
            builder.UseSetting("Auth:ClientId", "sales-spa-bff");
            builder.UseSetting("Auth:ClientSecret", "test-secret");
        });

    private static WebApplicationFactory<SalesSpaBffEntryPoint> CreateAuthenticatedProxyBffFactory(
        SpyUserTokenManager tokenManager,
        CapturingForwarderHttpHandler downstreamHandler) =>
        new WebApplicationFactory<SalesSpaBffEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("SpaDevServer:Enabled", "false");
            builder.UseSetting("Auth:Authority", "https://localhost:7201");
            builder.UseSetting("Auth:ClientId", "sales-spa-bff");
            builder.UseSetting("Auth:ClientSecret", "test-secret");
            builder.UseSetting("services:sales-api:https:0", "https://sales-api.test");
            builder.ConfigureTestServices(services =>
            {
                services
                    .AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = TestBffAuthHandler.SchemeName;
                        options.DefaultChallengeScheme = TestBffAuthHandler.SchemeName;
                    })
                    .AddScheme<AuthenticationSchemeOptions, TestBffAuthHandler>(TestBffAuthHandler.SchemeName, _ => { });

                services.RemoveAll<IUserTokenManager>();
                services.AddSingleton<IUserTokenManager>(tokenManager);

                services.RemoveAll<IForwarderHttpClientFactory>();
                services.AddSingleton<IForwarderHttpClientFactory>(
                    new CapturingForwarderHttpClientFactory(downstreamHandler));
            });
        });

    [Fact]
    public async Task BffUserEndpoint_ReturnsAnonymousStateAndCsrfToken_WithNoStore()
    {
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateBffFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.GetAsync("/bff/user");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);

        BffUserPayload? payload = await response.Content.ReadFromJsonAsync<BffUserPayload>();
        Assert.NotNull(payload);
        Assert.False(payload!.IsAuthenticated);
        Assert.Equal("/bff/login", payload.LoginUrl);
        Assert.Equal("/bff/logout", payload.LogoutUrl);
        Assert.False(string.IsNullOrWhiteSpace(payload.CsrfToken));
    }

    [Fact]
    public async Task ProxiedApiRoute_WithoutCsrfHeader_ReturnsBadRequest()
    {
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateBffFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.GetAsync("/api/v1/catalog/items");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task LogoutPost_WithoutAntiforgeryToken_ReturnsBadRequest()
    {
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateBffFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.PostAsync("/bff/logout", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Login_WithExternalReturnUrl_RejectsOpenRedirect()
    {
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateBffFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        // External OIDC authority is unreachable in isolated unit test, or throws HttpRequestException when fetching discovery.
        // We assert it never redirects to evil.example even if discovery fails or succeeds.
        try
        {
            using HttpResponseMessage response = await client.GetAsync("/bff/login?returnUrl=https://evil.example");
            if (response.Headers.Location is not null)
                Assert.DoesNotContain("evil.example", response.Headers.Location.ToString(), StringComparison.OrdinalIgnoreCase);
        }
        catch (HttpRequestException)
        {
            // Expected when IdentityServer at https://localhost:7201 is not running during isolated test execution.
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("orders")]
    [InlineData("https://evil.example")]
    [InlineData("http://evil.example/path")]
    [InlineData("javascript:alert(1)")]
    [InlineData("//example.com")]
    [InlineData("///example.com")]
    [InlineData("/\\example.com")]
    [InlineData("/\t/example.com")]
    [InlineData("/\r/example.com")]
    [InlineData("/\n/example.com")]
    [InlineData("/\0/example.com")]
    [InlineData("/\x7F/example.com")]
    [InlineData("/orders\t")]
    [InlineData("/orders\r\nLocation: https://evil.example")]
    [InlineData("/orders?q=\x1F")]
    public void IsSafeLocalUrl_RejectsUnsafeOrControlCharacterUrls(string? returnUrl)
    {
        Assert.False(LocalUrlValidator.IsSafeLocalUrl(returnUrl));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/orders")]
    [InlineData("/orders?page=2#top")]
    [InlineData("/orders?q=hello%20world&next=%2Fcheckout")]
    public void IsSafeLocalUrl_AcceptsValidLocalUrls(string returnUrl)
    {
        Assert.True(LocalUrlValidator.IsSafeLocalUrl(returnUrl));
    }

    [Theory]
    [InlineData("/bff/login?returnUrl=/%09/example.com", "/")]
    [InlineData("/bff/login?returnUrl=/%0D/example.com", "/")]
    [InlineData("/bff/login?returnUrl=/%0A/example.com", "/")]
    [InlineData("/bff/login?returnUrl=//example.com", "/")]
    [InlineData("/bff/login?returnUrl=/\\example.com", "/")]
    [InlineData("/bff/login?returnUrl=https://evil.example", "/")]
    [InlineData("/bff/login?returnUrl=/", "/")]
    [InlineData("/bff/login?returnUrl=/orders", "/orders")]
    [InlineData("/bff/login?returnUrl=%2Forders%3Fpage%3D2%23top", "/orders?page=2#top")]
    public async Task Login_SanitizesReturnUrlBeforeIssuingChallenge(string requestUri, string expectedRedirectUri)
    {
        CapturingAuthenticationService authService = new();
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateBffFactory().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IAuthenticationService>();
                services.AddSingleton<IAuthenticationService>(authService);
            }));

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.GetAsync(requestUri);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(expectedRedirectUri, authService.LastChallengeRedirectUri);
    }

    [Fact]
    public async Task AuthenticatedUser_PublicReadRoutes_SkipTokenLookupAndStripAuthAndCookieHeaders()
    {
        var tokenManager = new SpyUserTokenManager();
        var downstreamHandler = new CapturingForwarderHttpHandler();

        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory =
            CreateAuthenticatedProxyBffFactory(tokenManager, downstreamHandler);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        string itemId = Guid.Parse("11111111-1111-1111-1111-111111111101").ToString();
        string[] publicPaths =
        [
            "/api/v1/catalog/items",
            $"/api/v1/catalog/items/{itemId}",
            "/api/v1/info"
        ];

        foreach (string path in publicPaths)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-CSRF", "1");
            request.Headers.Add("Cookie", "Sales.Spa.Bff.Auth=fake-session-cookie");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "inbound-client-token");

            using HttpResponseMessage response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            Assert.Equal(0, tokenManager.GetAccessTokenCallCount);

            CapturedDownstreamRequest captured = Assert.Single(downstreamHandler.DrainRequests());
            Assert.Equal(HttpMethod.Get, captured.Method);
            Assert.Equal(path, captured.Path);
            Assert.Null(captured.Authorization);
            Assert.False(captured.HasCookieHeader);
        }
    }

    [Fact]
    public async Task AuthenticatedUser_ProtectedRoutes_InvokeTokenLookupAndAttachBearerWithoutCookie()
    {
        var tokenManager = new SpyUserTokenManager();
        var downstreamHandler = new CapturingForwarderHttpHandler();

        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory =
            CreateAuthenticatedProxyBffFactory(tokenManager, downstreamHandler);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        (HttpMethod Method, string Path, HttpContent? Content)[] protectedRequests =
        [
            (HttpMethod.Post, "/api/v1/catalog/items", JsonContent.Create(new { Sku = "SKU-900", Name = "Widget", UnitPrice = 19.99m })),
            (HttpMethod.Get, "/api/v1/me", null),
            (HttpMethod.Get, "/api/v1/orders", null)
        ];

        int expectedCalls = 0;
        foreach ((HttpMethod method, string path, HttpContent? content) in protectedRequests)
        {
            using var request = new HttpRequestMessage(method, path) { Content = content };
            request.Headers.Add("X-CSRF", "1");
            request.Headers.Add("Cookie", "Sales.Spa.Bff.Auth=fake-session-cookie");

            using HttpResponseMessage response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            expectedCalls++;
            Assert.Equal(expectedCalls, tokenManager.GetAccessTokenCallCount);

            CapturedDownstreamRequest captured = Assert.Single(downstreamHandler.DrainRequests());
            Assert.Equal(method, captured.Method);
            Assert.Equal(path, captured.Path);
            Assert.NotNull(captured.Authorization);
            Assert.Equal("Bearer", captured.Authorization!.Scheme);
            Assert.Equal(SpyUserTokenManager.IssuedAccessToken, captured.Authorization.Parameter);
            Assert.False(captured.HasCookieHeader);
        }
    }

    private sealed class CapturingAuthenticationService : IAuthenticationService
    {
        public string? LastChallengeRedirectUri { get; private set; }

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            LastChallengeRedirectUri = properties?.RedirectUri;
            context.Response.StatusCode = StatusCodes.Status302Found;
            return Task.CompletedTask;
        }

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;
    }

    private sealed record BffUserPayload(
        bool IsAuthenticated,
        string? Sub,
        string? Name,
        string[] Roles,
        string LoginUrl,
        string LogoutUrl,
        string CsrfToken);

    private sealed record CapturedDownstreamRequest(
        HttpMethod Method,
        string Path,
        AuthenticationHeaderValue? Authorization,
        bool HasCookieHeader);

    private sealed class SpyUserTokenManager : IUserTokenManager
    {
        public const string IssuedAccessToken = "test-access-token";

        private int _getAccessTokenCallCount;

        public int GetAccessTokenCallCount => Volatile.Read(ref _getAccessTokenCallCount);

        public Task<TokenResult<UserToken>> GetAccessTokenAsync(
            ClaimsPrincipal user,
            UserTokenRequestParameters? parameters = null,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _getAccessTokenCallCount);

            UserToken token = new()
            {
                AccessToken = AccessToken.Parse(IssuedAccessToken),
                AccessTokenType = AccessTokenType.Parse("Bearer"),
                ClientId = ClientId.Parse("sales-spa-bff"),
                Expiration = DateTimeOffset.UtcNow.AddHours(1)
            };

            return Task.FromResult(TokenResult.Success(token));
        }

        public Task RevokeRefreshTokenAsync(
            ClaimsPrincipal user,
            UserTokenRequestParameters? parameters = null,
            CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class TestBffAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "TestBffAuth";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            ClaimsIdentity identity = new(
                [
                    new Claim("sub", "alice"),
                    new Claim("name", "Alice")
                ],
                SchemeName);

            AuthenticationTicket ticket = new(new ClaimsPrincipal(identity), SchemeName);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    private sealed class CapturingForwarderHttpClientFactory(CapturingForwarderHttpHandler handler) : IForwarderHttpClientFactory
    {
        public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context) =>
            new(handler, disposeHandler: false);
    }

    private sealed class CapturingForwarderHttpHandler : HttpMessageHandler
    {
        private readonly ConcurrentQueue<CapturedDownstreamRequest> _requests = new();

        public IReadOnlyList<CapturedDownstreamRequest> DrainRequests()
        {
            List<CapturedDownstreamRequest> drained = [];
            while (_requests.TryDequeue(out CapturedDownstreamRequest? item))
                drained.Add(item);

            return drained;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _requests.Enqueue(new CapturedDownstreamRequest(
                request.Method,
                request.RequestUri?.AbsolutePath ?? string.Empty,
                request.Headers.Authorization,
                request.Headers.Contains("Cookie")));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { ok = true })
            });
        }
    }
}

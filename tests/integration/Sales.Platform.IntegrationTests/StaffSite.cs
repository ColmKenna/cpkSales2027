using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Sales.Api;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Web;
using Sales.Web.Services;

namespace Sales.Platform.IntegrationTests;

// Real Web cookies, API bearer authentication and SQLite. Only the identity provider is simulated.
public sealed class StaffSite : IAsyncLifetime
{
    private const string Issuer = "https://identity.test";
    private static readonly Uri WebUri = new("https://localhost:7203");
    private readonly SymmetricSecurityKey _key = new(RandomNumberGenerator.GetBytes(32));
    private readonly ConcurrentDictionary<string, Account> _accounts = new();
    private readonly WebApplicationFactory<SalesApiEntryPoint> _api;
    private readonly WebApplicationFactory<SalesWebEntryPoint> _web;

    internal sealed class Mailbox : IOrderingMail
    {
        internal ConcurrentQueue<(string? Recipient, string Path)> Messages { get; } = new();

        /// <summary>Whether the mail server refuses what is sent.</summary>
        internal bool IsDown { get; set; }

        public Task SendAsync(string? recipient, string path, CancellationToken token)
        {
            if (IsDown)
                throw new IOException("The mail server is down.");
            Messages.Enqueue((recipient, path));
            return Task.CompletedTask;
        }
    }

    internal Mailbox Mail { get; } = new();

    public StaffSite()
    {
        _api = new WebApplicationFactory<SalesApiEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development").UseSqliteOrderingDatabase();
            builder.UseSetting("OrderCutOff:Time", TestCutOff.FarAwayTime());
            builder.UseSetting("SyncReminder:LateFrom", "15:30");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IOrderingMail>(Mail);
                services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    options.Configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                    options.TokenValidationParameters.IssuerSigningKey = _key;
                });
                services.AddHttpClient<StaffRoleClient>()
                    .ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Clear())
                    .ConfigurePrimaryHttpMessageHandler(() => new DirectoryHandler(_accounts));
            });
        });
        _web = new WebApplicationFactory<SalesWebEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Auth:ClientSecret", "test-secret");
            builder.ConfigureTestServices(services =>
            {
                services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
                    options.Configuration = new OpenIdConnectConfiguration
                    {
                        Issuer = Issuer,
                        AuthorizationEndpoint = Issuer + "/connect/authorize",
                        TokenEndpoint = Issuer + "/connect/token",
                        EndSessionEndpoint = Issuer + "/connect/endsession"
                    });
                void AddTestApiClient<TClient>(bool intercept = true) where TClient : class =>
                    services.AddHttpClient<TClient>(client => client.BaseAddress = new Uri("https://localhost"))
                        .ConfigurePrimaryHttpMessageHandler(() => intercept
                            ? new InterceptingHandler(this, _api.Server.CreateHandler())
                            : _api.Server.CreateHandler());

                AddTestApiClient<SalesAuthorizedApiClient>();
                AddTestApiClient<HeadOfficeGeographyClient>();
                AddTestApiClient<HeadOfficeCustomerClient>();
                AddTestApiClient<HeadOfficeLocationProfileClient>();
                AddTestApiClient<HeadOfficeCatalogClient>();
                AddTestApiClient<HeadOfficeRangeClient>();
                AddTestApiClient<HeadOfficeDuplicateClient>();
                AddTestApiClient<HeadOfficePriceTierClient>();
                AddTestApiClient<HeadOfficePromotionClient>();
                AddTestApiClient<HeadOfficeRestrictionGroupClient>();
                AddTestApiClient<HeadOfficeOrdersClient>();
                AddTestApiClient<HeadOfficeStockAllocationClient>();
                AddTestApiClient<ManagerClient>();
                AddTestApiClient<RepClient>();
                AddTestApiClient<CustomerAccessClient>();
                AddTestApiClient<BuyerClient>();
                AddTestApiClient<SalesPublicApiClient>(intercept: false);
            });
        });
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    internal IServiceProvider ApiServices => _api.Services;

    /// <summary>Uses services of Sales.Api in a scope of their own, as each request does.</summary>
    internal async Task<T> RunInScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using AsyncServiceScope scope = ApiServices.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    /// <summary>Uses the database of Sales.Api with a context of its own.</summary>
    internal Task<T> WithDbAsync<T>(Func<OrderingDbContext, Task<T>> action) =>
        RunInScopeAsync(services => action(services.GetRequiredService<OrderingDbContext>()));

    /// <summary>Optional hook to observe, synchronize, or fault staff and buyer requests to Sales.Api.</summary>
    internal Func<HttpRequestMessage, CancellationToken, Func<Task<HttpResponseMessage>>, Task<HttpResponseMessage>>? ApiInterceptor { get; set; }

    public async ValueTask DisposeAsync()
    {
        await _web.DisposeAsync();
        await _api.DisposeAsync();
    }

    public sealed class Account(string subject, string token, string[] roles)
    {
        private int _roleChecks;

        public string Subject { get; } = subject;
        public string Token { get; } = token;
        public string[] Roles { get; set; } = roles;
        public string? Name { get; set; }
        public string Email => $"{Subject}@example.com";
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        /// <summary>Replaces the identity server's whole reply, for replies it should never send.</summary>
        public Func<HttpResponseMessage>? Reply { get; set; }

        /// <summary>How many times the identity server has been asked for this account's roles.</summary>
        public int RoleChecks => Volatile.Read(ref _roleChecks);

        internal void CountRoleCheck() => Interlocked.Increment(ref _roleChecks);
    }

    public Account CreateAccount(string[] roles, string scope = "api")
    {
        string subject = Guid.NewGuid().ToString();
        string token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = "api-resource",
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.HmacSha256),
            Subject = Principal(subject, roles, scope)
        });
        return _accounts[token] = new Account(subject, token, roles);
    }

    private static ClaimsIdentity Principal(string subject, string[] roles, string scope) =>
        new([new Claim("sub", subject), new Claim("name", "Staff member"), new Claim("scope", scope),
            .. roles.Select(role => new Claim("role", role))], "Cookies", "name", "role");

    public HttpClient Api(Account? account = null)
    {
        HttpClient client = _api.CreateDefaultClient(new Uri("https://localhost"));
        if (account is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", account.Token);
        return client;
    }

    public HttpClient Browser(Account? account = null, bool expired = false)
    {
        var cookies = new CookieContainer();
        if (account is not null)
        {
            const string scheme = CookieAuthenticationDefaults.AuthenticationScheme;
            var options = _web.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(Principal(account.Subject, account.Roles, "api")), scheme);
            ticket.Properties.ExpiresUtc = expired ? DateTimeOffset.UnixEpoch : DateTimeOffset.MaxValue;
            ticket.Properties.StoreTokens([
                new AuthenticationToken { Name = "access_token", Value = account.Token },
                new AuthenticationToken { Name = "expires_at", Value = DateTimeOffset.MaxValue.ToString("o") },
                new AuthenticationToken { Name = "token_type", Value = "Bearer" }
            ]);
            cookies.Add(WebUri, new Cookie(options.Cookie.Name!, options.TicketDataFormat.Protect(ticket), "/"));
        }

        return _web.CreateDefaultClient(WebUri, new CookieContainerHandler(cookies));
    }

    public string? ReturnUrl(Uri challenge)
    {
        var options = _web.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);
        string state = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(challenge.Query)["state"].ToString();
        return options.StateDataFormat.Unprotect(state)?.RedirectUri;
    }

    private sealed class DirectoryHandler(ConcurrentDictionary<string, Account> accounts) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Account account = accounts[request.Headers.Authorization!.Parameter!];
            if (request.RequestUri?.AbsolutePath == "/api/role-members")
                return Task.FromResult(ReadMembers(request.RequestUri, account));

            Assert.Equal("/api/me/roles", request.RequestUri?.AbsolutePath);
            account.CountRoleCheck();
            if (account.Reply is not null)
                return Task.FromResult(account.Reply());

            return Task.FromResult(new HttpResponseMessage(account.Status)
            {
                Content = JsonContent.Create(new { sub = account.Subject, name = account.Name, email = account.Email, account.Roles })
            });
        }

        // The AppHost lets a Sales Manager read who the reps are, and nothing else.
        private HttpResponseMessage ReadMembers(Uri uri, Account caller)
        {
            string role = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query)["role"].ToString();
            if (role != "Field Salesperson" || !caller.Roles.Contains("Sales Manager"))
                return new HttpResponseMessage(HttpStatusCode.Forbidden);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(accounts.Values
                    .Where(account => account.Roles.Contains(role))
                    .Select(account => new { sub = account.Subject, name = account.Name, email = account.Email }))
            };
        }
    }

    private sealed class InterceptingHandler(StaffSite site, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            site.ApiInterceptor is { } interceptor
                ? interceptor(request, cancellationToken, () => base.SendAsync(request, cancellationToken))
                : base.SendAsync(request, cancellationToken);
    }
}

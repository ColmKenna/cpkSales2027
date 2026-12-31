using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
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

/// <summary>
///     Sales.Web and Sales.Api with real cookies, bearer authentication and SQLite. Only the identity provider is
///     simulated. Each site has a database, accounts and a mailbox of its own.
/// </summary>
/// <remarks>
///     Starting the two applications takes seconds, so a site that is finished leaves them running for the next one. A
///     test may therefore change anything that belongs to its site, but not the services of the applications.
/// </remarks>
public sealed class StaffSite : IAsyncLifetime
{
    private const string Issuer = "https://identity.test";
    private static readonly Uri WebUri = new("https://localhost:7203");
    private static readonly ConcurrentBag<Applications> Idle = [];
    private static int _sites;

    private readonly ConcurrentDictionary<string, Account> _accounts = new();
    private readonly Applications _applications;

    // The applications limit how often one address may sign in, so each site is a client of its own.
    private readonly IPAddress _clientAddress;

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
        int number = Interlocked.Increment(ref _sites);
        _clientAddress = new IPAddress([10, 0, (byte)(number >> 8), (byte)number]);
        _applications = Idle.TryTake(out Applications? idle) ? idle : new Applications();
        _applications.Site = this;
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    internal IServiceProvider ApiServices => _applications.Api.Services;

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
        await ApiServices.GetRequiredService<SqliteOrderingDatabase>().ResetAsync();
        Idle.Add(_applications);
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
            SigningCredentials = new SigningCredentials(_applications.Key, SecurityAlgorithms.HmacSha256),
            Subject = Principal(subject, roles, scope)
        });
        return _accounts[token] = new Account(subject, token, roles);
    }

    private static ClaimsIdentity Principal(string subject, string[] roles, string scope) =>
        new([new Claim("sub", subject), new Claim("name", "Staff member"), new Claim("scope", scope),
            .. roles.Select(role => new Claim("role", role))], "Cookies", "name", "role");

    public HttpClient Api(Account? account = null)
    {
        HttpClient client = _applications.Api.CreateDefaultClient(new Uri("https://localhost"));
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
            var options = _applications.Web.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(Principal(account.Subject, account.Roles, "api")), scheme);
            ticket.Properties.ExpiresUtc = expired ? DateTimeOffset.UnixEpoch : DateTimeOffset.MaxValue;
            ticket.Properties.StoreTokens([
                new AuthenticationToken { Name = "access_token", Value = account.Token },
                new AuthenticationToken { Name = "expires_at", Value = DateTimeOffset.MaxValue.ToString("o") },
                new AuthenticationToken { Name = "token_type", Value = "Bearer" }
            ]);
            cookies.Add(WebUri, new Cookie(options.Cookie.Name!, options.TicketDataFormat.Protect(ticket), "/"));
        }

        return _applications.Web.CreateDefaultClient(WebUri, new CookieContainerHandler(cookies));
    }

    public string? ReturnUrl(Uri challenge)
    {
        var options = _applications.Web.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);
        string state = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(challenge.Query)["state"].ToString();
        return options.StateDataFormat.Unprotect(state)?.RedirectUri;
    }

    private sealed class DirectoryHandler(Applications applications) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Account account = applications.Site._accounts[request.Headers.Authorization!.Parameter!];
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
                Content = JsonContent.Create(applications.Site._accounts.Values
                    .Where(account => account.Roles.Contains(role))
                    .Select(account => new { sub = account.Subject, name = account.Name, email = account.Email }))
            };
        }
    }

    private sealed class InterceptingHandler(Applications applications, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            applications.Site.ApiInterceptor is { } interceptor
                ? interceptor(request, cancellationToken, () => base.SendAsync(request, cancellationToken))
                : base.SendAsync(request, cancellationToken);
    }

    /// <summary>The running applications, which one site at a time uses.</summary>
    private sealed class Applications
    {
        public Applications()
        {
            Api = new WebApplicationFactory<SalesApiEntryPoint>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development").UseSqliteOrderingDatabase();
                builder.UseSetting("OrderCutOff:Time", TestCutOff.FarAwayTime());
                builder.UseSetting("SyncReminder:LateFrom", "15:30");
                builder.ConfigureTestServices(services =>
                {
                    services.AddScoped<IOrderingMail>(_ => Site.Mail);
                    services.AddSingleton<IStartupFilter>(new ClientAddressFilter(this));
                    services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                    {
                        options.Configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                        options.TokenValidationParameters.IssuerSigningKey = Key;
                    });
                    services.AddHttpClient<StaffRoleClient>()
                        .ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Clear())
                        .ConfigurePrimaryHttpMessageHandler(() => new DirectoryHandler(this));
                });
            });
            Web = new WebApplicationFactory<SalesWebEntryPoint>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("Auth:ClientSecret", "test-secret");
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<IStartupFilter>(new ClientAddressFilter(this));
                    // Failures that one test asks for would otherwise stop the requests of the tests after it.
                    services.ConfigureAll<HttpStandardResilienceOptions>(options =>
                        options.CircuitBreaker.MinimumThroughput = int.MaxValue);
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
                                ? new InterceptingHandler(this, Api.Server.CreateHandler())
                                : Api.Server.CreateHandler());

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

        public WebApplicationFactory<SalesApiEntryPoint> Api { get; }
        public WebApplicationFactory<SalesWebEntryPoint> Web { get; }
        public SymmetricSecurityKey Key { get; } = new(RandomNumberGenerator.GetBytes(32));
        public StaffSite Site { get; set; } = null!;
    }

    private sealed class ClientAddressFilter(Applications applications) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                context.Connection.RemoteIpAddress = applications.Site._clientAddress;
                return following(context);
            });
            next(app);
        };
    }
}

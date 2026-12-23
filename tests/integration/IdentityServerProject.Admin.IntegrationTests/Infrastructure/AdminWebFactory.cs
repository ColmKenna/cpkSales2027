using System.Security.Claims;
using System.Text.Encodings.Web;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Options;
using Duende.IdentityServer.Services;
using IdentityServerProject.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

public class AdminWebFactory : WebApplicationFactory<Program>
{
    /// <summary>Differs from the default, so a page that ignores the setting fails its test.</summary>
    public const string ApplicationName = "Fourth Coffee";

    private SqliteConnection? _operationalConnection;
    internal string DatabaseConnectionString { get; init; } = "DataSource=:memory:";
    public DbCommandCounter IdentityCommands { get; } = new();
    public DbCommandCounter ConfigurationCommands { get; } = new();
    public DbCommandCounter PersistedGrantCommands { get; } = new();
    public RecordingBackChannelLogoutService BackChannelLogout { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("AllowedHosts", "localhost");
        builder.UseSetting("Accounts:ApplicationName", ApplicationName);
        builder.UseSetting("Seed:SysAdminPassword", "Password123!");
        builder.UseSetting("Seed:SysAdminEmail", "admin@example.com");
        builder.UseSetting("ConnectionStrings:IdentityDb", "Server=localhost;Database=dummy;");
        builder.UseSetting("ConnectionStrings:IdentityConfigDb", "Server=localhost;Database=dummy;");
        builder.UseSetting("ConnectionStrings:IdentityOperationalDb",
            "Server=localhost;Database=dummy;");

        builder.ConfigureLogging(logging => logging.ClearProviders());

        builder.ConfigureTestServices(services =>
        {
            var connection = new Lazy<SqliteConnection>(() =>
            {
                var database = new SqliteConnection(DatabaseConnectionString);
                database.Open();
                return database;
            });
            services.AddSingleton(_ => connection.Value);

            // Remove existing health checks to avoid duplicates
            var healthCheckDescriptors = services.Where(d => d.ServiceType == typeof(HealthCheckRegistration)).ToList();
            foreach (ServiceDescriptor descriptor in healthCheckDescriptors) services.Remove(descriptor);
            services.Configure<HealthCheckServiceOptions>(options => { options.Registrations.Clear(); });

            // Duende registers a background grant-cleanup service once EnableTokenCleanup is
            // on. WebApplicationFactory disposes hosts it never started, and that service
            // throws "Not started. Call Start first." from StopAsync in that case, failing
            // whichever test happened to own the factory — intermittently, because it depends
            // on whether that host was started first. Production wants the service running;
            // this harness only needs the option to still read as enabled.
            var tokenCleanupHosts = services
                .Where(d => d.ServiceType == typeof(IHostedService)
                            && d.ImplementationType?.Name == "TokenCleanupHost")
                .ToList();
            foreach (ServiceDescriptor descriptor in tokenCleanupHosts) services.Remove(descriptor);


            // Override IdentityServer DbContexts directly on the singletons
            ServiceDescriptor? configStoreOptions =
                services.FirstOrDefault(d => d.ServiceType == typeof(ConfigurationStoreOptions));
            if (configStoreOptions?.ImplementationInstance is ConfigurationStoreOptions configOptions)
                configOptions.ConfigureDbContext = b => b
                    .UseSqlite(connection.Value)
                    .AddInterceptors(ConfigurationCommands);

            var operationalConnection = new Lazy<SqliteConnection>(() =>
            {
                var database = new SqliteConnection("DataSource=:memory:");
                database.Open();
                _operationalConnection = database;
                return database;
            });

            ServiceDescriptor? opStoreOptions =
                services.FirstOrDefault(d => d.ServiceType == typeof(OperationalStoreOptions));
            if (opStoreOptions?.ImplementationInstance is OperationalStoreOptions opOptions)
                opOptions.ConfigureDbContext = b => b
                    .UseSqlite(operationalConnection.Value)
                    .AddInterceptors(PersistedGrantCommands);

            // Remove ApplicationDbContext to re-register it
            services.RemoveDbContext<ApplicationDbContext>();

            // Re-register ApplicationDbContext by manually instantiating it, 
            // bypassing any hidden Aspire AddDbContext/Pool extensions that might cache SQL Server
            services.AddScoped<ApplicationDbContext>(sp =>
            {
                var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();
                optionsBuilder
                    .UseSqlite(sp.GetRequiredService<SqliteConnection>())
                    .AddInterceptors(IdentityCommands);
                return new ApplicationDbContext(optionsBuilder.Options);
            });

            // This harness creates a composite SQLite schema explicitly around host
            // construction. Production migration readiness is covered by real-SQL tests.
            services.AddScoped<IDatabaseSchemaReadinessValidator, TestingSchemaReadinessValidator>();

            // Isolate test Data Protection
            services.AddDataProtection().UseEphemeralDataProtectionProvider();

            services.RemoveAll<IBackChannelLogoutService>();
            services.AddSingleton<IBackChannelLogoutService>(BackChannelLogout);

            // Add test authentication handler
            services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = "TestScheme";
                    options.DefaultChallengeScheme = "TestScheme";
                })
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("TestScheme", options => { });
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        IHost host = base.CreateHost(builder);
        using IServiceScope scope = host.Services.CreateScope();

        // A restart reuses the complete schema kept alive by the test's anchor connection.
        if (scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreated())
        {
            CreateTablesForSharedConnection(scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>());
        }

        scope.ServiceProvider.GetRequiredService<PersistedGrantDbContext>().Database.EnsureCreated();

        return host;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            Interlocked.Exchange(ref _operationalConnection, null)?.Dispose();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        SqliteConnection? connection = Interlocked.Exchange(ref _operationalConnection, null);
        if (connection is not null)
        {
            await connection.DisposeAsync();
        }
    }

    private static void CreateTablesForSharedConnection(DbContext context)
    {
        var creator = (RelationalDatabaseCreator)
            context.Database.GetService<IDatabaseCreator>();
        creator.CreateTables();
    }

    public async Task RunInScopeAsync(Func<IServiceProvider, Task> action)
    {
        using IServiceScope scope = Services.CreateScope();

        await action(scope.ServiceProvider);
    }
}

public class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string mode = Request.Headers["X-Test-Auth"].ToString();
        if (string.Equals(mode, "anonymous", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(AuthenticateResult.NoResult());

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, "admin-test-id"),
            new(ClaimTypes.Name, "admin@example.com")
        };

        if (!string.Equals(mode, "non-admin", StringComparison.OrdinalIgnoreCase))
            claims.Add(new Claim(ClaimTypes.Role, Config.SysAdminRole));

        var identity = new ClaimsIdentity(claims, "TestScheme");
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, "TestScheme");

        return Task.FromResult(AuthenticateResult.Success(ticket));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        string returnUrl = Uri.EscapeDataString($"{Request.PathBase}{Request.Path}{Request.QueryString}");
        Response.Redirect($"/Account/Login?returnUrl={returnUrl}");
        return Task.CompletedTask;
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.Redirect("/Account/AccessDenied");
        return Task.CompletedTask;
    }
}

internal sealed class TestingSchemaReadinessValidator : IDatabaseSchemaReadinessValidator
{
    public Task EnsureReadyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
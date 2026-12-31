using System.Collections.Concurrent;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Options;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using IdentityServerProject.Data;
using IdentityServerProject.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

[CollectionDefinition(Name)]
public sealed class Task02SqlServerCollection : ICollectionFixture<Task02SqlServerFactory>
{
    public const string Name = "TASK-02 SQL Server";
}

/// <summary>
///     The application on disposable, migration-backed SQL Server databases, for isolation and retry tests. These
///     tests never use SQLite or EF InMemory for transaction assertions.
/// </summary>
public sealed class Task02SqlServerFactory(AdminSqlServer server) : WebApplicationFactory<Program>, IAsyncLifetime
{
    private string _connectionStringTemplate = null!;
    private readonly string _configurationDatabase = $"Task02_Configuration_{Guid.NewGuid():N}";
    private readonly string _identityDatabase = $"Task02_Identity_{Guid.NewGuid():N}";
    private readonly string _operationalDatabase = $"Task02_Operational_{Guid.NewGuid():N}";
    private bool _databasesDeleted;

    public string IdentityConnectionString { get; private set; } = null!;
    public string ConfigurationConnectionString { get; private set; } = null!;
    public string OperationalConnectionString { get; private set; } = null!;
    public RecordingBackChannelLogoutService BackChannelLogout { get; } = new();
    public DbCommandCounter IdentityCommands { get; } = new();

    public async ValueTask InitializeAsync()
    {
        _connectionStringTemplate = await server.GetConnectionStringTemplateAsync();
        IdentityConnectionString = BuildConnectionString(_identityDatabase);
        ConfigurationConnectionString = BuildConnectionString(_configurationDatabase);
        OperationalConnectionString = BuildConnectionString(_operationalDatabase);
        await CreateSchemaAsync();
        await using var scope = Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        await SeedData.SeedSysAdminAsync(userManager, roleManager, "admin@example.com", "Password123!");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("AllowedHosts", "localhost");
        builder.UseSetting("ConnectionStrings:IdentityDb", IdentityConnectionString);
        builder.UseSetting("ConnectionStrings:IdentityConfigDb", ConfigurationConnectionString);
        builder.UseSetting("ConnectionStrings:IdentityOperationalDb", OperationalConnectionString);
        builder.UseSetting("Seed:SysAdminEmail", "admin@example.com");
        builder.UseSetting("Seed:SysAdminPassword", "Password123!");
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureTestServices(services =>
        {
            services.RemoveDbContext<ApplicationDbContext>();
            services.AddScoped(sp => new ApplicationDbContext(
                SqlOptions<ApplicationDbContext>(IdentityConnectionString)
                    .AddInterceptors(IdentityCommands)
                    .Options,
                sp.GetRequiredService<ICurrentRolesCacheInvalidator>()));
            services.RemoveTokenCleanupHost();
            services.SkipSigningKeyDelay();
            services.RemoveAll<IBackChannelLogoutService>();
            services.AddSingleton<IBackChannelLogoutService>(BackChannelLogout);
        });
    }

    public HttpClient CreateHttpsClient(bool allowAutoRedirect = false) => CreateClient(
        new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = allowAutoRedirect,
            BaseAddress = new Uri("https://localhost")
        });

    public async Task RunInScopeAsync(Func<IServiceProvider, Task> action)
    {
        await using AsyncServiceScope scope = Services.CreateAsyncScope();
        await action(scope.ServiceProvider);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;

        if (!_databasesDeleted)
        {
            DeleteDatabase<ApplicationDbContext>(IdentityConnectionString);
            DeleteDatabase<ConfigurationDbContext>(ConfigurationConnectionString, new ConfigurationStoreOptions());
            DeleteDatabase<PersistedGrantDbContext>(OperationalConnectionString, new OperationalStoreOptions());
            _databasesDeleted = true;
        }
    }

    private async Task CreateSchemaAsync()
    {
        await using (var identityDb = new ApplicationDbContext(
                         SqlOptions<ApplicationDbContext>(IdentityConnectionString).Options))
            await identityDb.Database.MigrateAsync();

        await using (ServiceProvider provider = StoreOptionsProvider(new ConfigurationStoreOptions()))
        await using (var configurationDb = new ConfigurationDbContext(
                         SqlOptions<ConfigurationDbContext>(ConfigurationConnectionString, provider).Options))
            await configurationDb.Database.MigrateAsync();

        await using ServiceProvider operationalProvider = StoreOptionsProvider(new OperationalStoreOptions());
        await using var operationalDb = new PersistedGrantDbContext(
            SqlOptions<PersistedGrantDbContext>(OperationalConnectionString, operationalProvider).Options);
        await operationalDb.Database.MigrateAsync();
    }

    private static DbContextOptionsBuilder<TContext> SqlOptions<TContext>(
        string connectionString,
        IServiceProvider? applicationServices = null)
        where TContext : DbContext
    {
        var builder = new DbContextOptionsBuilder<TContext>();
        if (applicationServices != null) builder.UseApplicationServiceProvider(applicationServices);

        builder.UseSqlServer(connectionString, sql =>
            sql.MigrationsAssembly(typeof(Program).Assembly.FullName).EnableRetryOnFailure());
        return builder;
    }

    private static ServiceProvider StoreOptionsProvider<TOptions>(TOptions options)
        where TOptions : class
    {
        var services = new ServiceCollection();
        services.AddSingleton(options);
        return services.BuildServiceProvider();
    }

    private static void DeleteDatabase<TContext>(string connectionString, object? storeOptions = null)
        where TContext : DbContext
    {
        try
        {
            ServiceProvider? provider = storeOptions switch
            {
                ConfigurationStoreOptions configuration => StoreOptionsProvider(configuration),
                OperationalStoreOptions operational => StoreOptionsProvider(operational),
                _ => null
            };

            using (provider)
            {
                DbContextOptions<TContext> options = SqlOptions<TContext>(connectionString, provider).Options;
                using var context = (TContext)Activator.CreateInstance(typeof(TContext), options)!;
                context.Database.EnsureDeleted();
            }
        }
        catch
        {
            // Test cleanup must not hide the test result. Names are unique, so a failed cleanup
            // cannot affect a later run and can be removed by the normal LocalDB maintenance job.
        }
    }

    public string BuildConnectionString(string database) =>
        _connectionStringTemplate.Replace("{database}", database, StringComparison.Ordinal);
}

public sealed class RecordingBackChannelLogoutService : IBackChannelLogoutService
{
    public ConcurrentQueue<LogoutNotificationContext> Calls { get; } = new();
    public Func<LogoutNotificationContext, CancellationToken, Task>? OnSendAsync { get; set; }

    public Task SendLogoutNotificationsAsync(
        LogoutNotificationContext notificationContext,
        CancellationToken cancellationToken = default)
    {
        Calls.Enqueue(notificationContext);
        return OnSendAsync?.Invoke(notificationContext, cancellationToken) ?? Task.CompletedTask;
    }

    public void Reset()
    {
        OnSendAsync = null;
        while (Calls.TryDequeue(out _))
        {
        }
    }
}
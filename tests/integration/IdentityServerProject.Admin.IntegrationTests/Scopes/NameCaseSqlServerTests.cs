using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Services.Apis;
using IdentityServerProject.Services.ApiScopes;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.IdentityResources;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Scopes;

/// <summary>
///     SQL Server ignores letter case when it looks up a name and in its unique indexes. SQLite does not,
///     so only these tests show what happens to a name that differs from an existing one by case alone.
/// </summary>
[Collection(Task02SqlServerCollection.Name)]
[Trait("Category", "SqlServer")]
public sealed class NameCaseSqlServerTests(Task02SqlServerFactory factory)
{
    private const string ApiResourceOwner = "ApiResource";
    private const string ApiScopeOwner = "ApiScope";
    private const string IdentityResourceOwner = "IdentityResource";
    private const string ClientOwner = "Client";

    private readonly string _id = Guid.NewGuid().ToString("N");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AttachScopeAsync_ScopeTypedInAnotherCase_AttachesTheExistingScopeOnce(bool alreadyAttached)
    {
        string resource = $"orders-{_id}", scope = $"orders.read.{_id}";
        await SeedAsync(
            new ApiScope { Name = scope },
            new ApiResource
            {
                Name = resource,
                Scopes = alreadyAttached ? [new ApiResourceScope { Scope = scope }] : []
            });

        await factory.RunInScopeAsync(async sp =>
        {
            AdminMutationResult result = await sp.GetRequiredService<IApiResourceEditorService>()
                .AttachScopeAsync(ScopeName.Create(resource), ScopeName.Create($"Orders.Read.{_id}"));
            Assert.True(result.Succeeded, result.ErrorMessage);
        });

        await factory.RunInScopeAsync(async sp => Assert.Equal([scope],
            await sp.GetRequiredService<ConfigurationDbContext>().ApiResources
                .Where(r => r.Name == resource).SelectMany(r => r.Scopes).Select(s => s.Scope).ToListAsync()));
    }

    [Theory]
    [InlineData(ApiResourceOwner)]
    [InlineData(ApiScopeOwner)]
    [InlineData(IdentityResourceOwner)]
    [InlineData(ClientOwner)]
    public async Task Create_NameDiffersOnlyByCase_IsRefusedAndAudited(string owner)
    {
        string name = $"orders-{_id}", typed = $"Orders-{_id}";
        await SeedAsync(owner switch
        {
            ApiResourceOwner => new ApiResource { Name = name },
            ApiScopeOwner => new ApiScope { Name = name },
            IdentityResourceOwner => new IdentityResource { Name = name },
            _ => new Client { ClientId = name, ClientName = name }
        });

        await factory.RunInScopeAsync(async sp =>
            Assert.Equal(AdminMutationStatus.Conflict, await CreateAsync(sp, owner, typed)));

        await factory.RunInScopeAsync(async sp =>
        {
            AuditLogEntry entry = await sp.GetRequiredService<ApplicationDbContext>().AuditLogEntries
                .AsNoTracking()
                .SingleAsync(e => e.TargetId == typed);
            Assert.Equal((AuditOutcome.Denied, AuditReasonCode.NameCollision), (entry.Outcome, entry.ReasonCode));
        });
    }

    [Fact]
    public async Task UpdateClientPermissionsAsync_ScopeTypedInAnotherCase_IsRefusedAsUnknown()
    {
        string clientId = $"client-{_id}", scope = $"orders.read.{_id}", typed = $"Orders.Read.{_id}";
        await SeedAsync(new ApiScope { Name = scope }, MachineClient(clientId));

        await factory.RunInScopeAsync(async sp =>
        {
            AdminMutationResult result = await sp.GetRequiredService<IClientPermissionsService>()
                .UpdateClientPermissionsAsync(ClientId.Create(clientId), ScopeSet.FromStrings([typed]));
            Assert.Equal($"Unknown scope(s): {typed}.", result.ErrorMessage);
        });
    }

    [Fact]
    public async Task UpdateClientAuthenticationAsync_AddressesDifferOnlyByCase_KeepsTheFirst()
    {
        string clientId = $"client-{_id}";
        await SeedAsync(MachineClient(clientId));

        await factory.RunInScopeAsync(async sp =>
        {
            AdminMutationResult result = await sp.GetRequiredService<IClientAuthenticationService>()
                .UpdateClientAuthenticationAsync(ClientId.Create(clientId), new ClientAuthenticationInputModel
                {
                    RequirePkce = true,
                    RequireClientSecret = false,
                    GrantTypes = ["authorization_code"],
                    RedirectUris = ["https://app.example.com/signin", "https://app.example.com/SignIn"],
                    PostLogoutRedirectUris = ["https://app.example.com/bye", "https://app.example.com/Bye"]
                });
            Assert.True(result.Succeeded, result.ErrorMessage);
        });

        await factory.RunInScopeAsync(async sp =>
        {
            ClientAuthenticationModel? saved = await sp.GetRequiredService<IClientAuthenticationService>()
                .GetClientAuthenticationAsync(ClientId.Create(clientId));
            Assert.Equal(["https://app.example.com/signin"], saved!.RedirectUris);
            Assert.Equal(["https://app.example.com/bye"], saved.PostLogoutRedirectUris);
        });
    }

    private static Client MachineClient(string clientId) => new()
    {
        ClientId = clientId,
        ClientName = clientId,
        RequireClientSecret = false,
        AllowedGrantTypes = [new ClientGrantType { GrantType = "client_credentials" }]
    };

    private static async Task<AdminMutationStatus> CreateAsync(IServiceProvider services, string owner, string name) =>
        owner switch
        {
            ApiResourceOwner => (await services.GetRequiredService<IApiResourceEditorService>()
                .SaveBasicsAsync(new SaveApiResourceBasicsCommand(null, ScopeName.Create(name), null, null))).Status,
            ApiScopeOwner => (await services.GetRequiredService<IApiScopeEditorService>()
                .CreateAsync(new CreateApiScopeCommand(ScopeName.Create(name), null, null))).Status,
            IdentityResourceOwner => (await services.GetRequiredService<IIdentityResourceEditorService>()
                .CreateAsync(new CreateIdentityResourceCommand(
                    ScopeName.Create(name), null, null, true, false, false, true, []))).Status,
            _ => (await services.GetRequiredService<IClientCreateService>()
                .CreateClientAsync(new ClientCreateInputModel
                {
                    ClientId = name,
                    ClientName = name,
                    SelectedPreset = ClientPresetIds.MachineToMachine
                })).Status
        };

    private Task SeedAsync(params object[] entities) => factory.RunInScopeAsync(async sp =>
    {
        ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
        db.AddRange(entities);
        await db.SaveChangesAsync();
    });
}

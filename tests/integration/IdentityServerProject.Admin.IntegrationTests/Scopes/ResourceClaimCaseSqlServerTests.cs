using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Services.Apis;
using IdentityServerProject.Services.ApiScopes;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.IdentityResources;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Scopes;

/// <summary>
///     The unique index on claim types follows the database collation, so SQL Server refuses a claim
///     type that differs from an existing one only by case. SQLite compares case-sensitively and cannot
///     show this.
/// </summary>
[Collection(Task02SqlServerCollection.Name)]
[Trait("Category", "SqlServer")]
public sealed class ResourceClaimCaseSqlServerTests(Task02SqlServerFactory factory)
{
    private const string ApiResourceOwner = "ApiResource";
    private const string ApiScopeOwner = "ApiScope";
    private const string IdentityResourceOwner = "IdentityResource";

    private readonly Task02SqlServerFactory _factory = factory;

    [Theory]
    [InlineData(ApiResourceOwner)]
    [InlineData(ApiScopeOwner)]
    [InlineData(IdentityResourceOwner)]
    public async Task AddClaimAsync_ClaimDiffersOnlyByCase_IsRefusedAndAudited(string owner)
    {
        string name = $"claim-case-{Guid.NewGuid():N}";
        await _factory.RunInScopeAsync(sp => SeedWithEmailClaimAsync(sp, owner, name));

        await _factory.RunInScopeAsync(sp => AddClaimAsync(sp, owner, name, "Email"));

        await _factory.RunInScopeAsync(async sp =>
        {
            Assert.Equal(["email"], await GetClaimTypesAsync(sp, owner, name));

            AuditLogEntry entry = await sp.GetRequiredService<ApplicationDbContext>().AuditLogEntries
                .AsNoTracking()
                .SingleAsync(e => e.TargetId == name);
            Assert.Equal(owner, entry.Category);
            Assert.Equal(AuditAction.AddClaim, entry.Action);
            Assert.Equal(AuditOutcome.Denied, entry.Outcome);
            Assert.Equal(AuditReasonCode.NameCollision, entry.ReasonCode);
        });
    }

    private static Task AddClaimAsync(IServiceProvider services, string owner, string name, string claimType)
    {
        var scopeName = ScopeName.Create(name);
        var claim = ClaimType.Create(claimType);

        return owner switch
        {
            ApiResourceOwner => services.GetRequiredService<IApiResourceEditorService>()
                .AddClaimAsync(new AddApiResourceClaimCommand(scopeName, claim)),
            ApiScopeOwner => services.GetRequiredService<IApiScopeEditorService>().AddClaimAsync(scopeName, claim),
            _ => services.GetRequiredService<IIdentityResourceEditorService>().AddClaimAsync(scopeName, claim)
        };
    }

    private static async Task SeedWithEmailClaimAsync(IServiceProvider services, string owner, string name)
    {
        ConfigurationDbContext db = services.GetRequiredService<ConfigurationDbContext>();
        db.Add<object>(owner switch
        {
            ApiResourceOwner => new ApiResource { Name = name, UserClaims = [new ApiResourceClaim { Type = "email" }] },
            ApiScopeOwner => new ApiScope { Name = name, UserClaims = [new ApiScopeClaim { Type = "email" }] },
            _ => new IdentityResource { Name = name, UserClaims = [new IdentityResourceClaim { Type = "email" }] }
        });
        await db.SaveChangesAsync();
    }

    private static Task<List<string>> GetClaimTypesAsync(IServiceProvider services, string owner, string name)
    {
        ConfigurationDbContext db = services.GetRequiredService<ConfigurationDbContext>();
        IQueryable<string> claimTypes = owner switch
        {
            ApiResourceOwner => db.ApiResources
                .Where(r => r.Name == name).SelectMany(r => r.UserClaims).Select(c => c.Type),
            ApiScopeOwner => db.ApiScopes
                .Where(s => s.Name == name).SelectMany(s => s.UserClaims).Select(c => c.Type),
            _ => db.IdentityResources
                .Where(r => r.Name == name).SelectMany(r => r.UserClaims).Select(c => c.Type)
        };

        return claimTypes.ToListAsync();
    }
}

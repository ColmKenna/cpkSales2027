using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject.Services.Apis;
using IdentityServerProject.Services.ApiScopes;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.IdentityResources;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Shared;

/// <summary>
///     Pins the results, audit entries, and cache invalidation of adding and removing user claims on
///     API resources, API scopes, and identity resources. The three services word some audit details
///     differently; those differences are recorded here on purpose.
/// </summary>
public sealed class ResourceClaimMutationCharacterizationTests : IDisposable
{
    public enum ClaimOwner
    {
        ApiResource,
        ApiScope,
        IdentityResource
    }

    private const string ResourceName = "orders";
    private const string InvalidateStep = "invalidate";
    private const string AuditStep = "audit";

    private const string ProtectedSuffix =
        " is a protected identity resource and cannot be modified. " +
        "It is required by the OpenID Connect protocol, or has been marked non-editable.";

    private readonly List<AdminAuditEvent> _auditEvents = [];
    private readonly Mock<IAuditWriter> _auditWriterMock = new();
    private readonly Mock<IConfigurationStoreCacheInvalidator> _cacheInvalidatorMock = new();
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly List<string> _steps = [];

    public ResourceClaimMutationCharacterizationTests()
    {
        _connection.Open();
        using ConfigurationDbContext context = CreateContext();
        context.Database.EnsureCreated();

        _auditWriterMock
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((e, _) =>
            {
                _auditEvents.Add(e);
                _steps.Add(AuditStep);
            })
            .Returns(Task.CompletedTask);

        _cacheInvalidatorMock
            .Setup(c => c.InvalidateResourcesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => _steps.Add(InvalidateStep))
            .Returns(Task.CompletedTask);
    }

    public void Dispose() => _connection.Dispose();

    [Theory]
    [InlineData(ClaimOwner.ApiResource, "Added claim 'email' to API Resource")]
    [InlineData(ClaimOwner.ApiScope, "Added claim 'email' to API Scope 'orders'")]
    [InlineData(ClaimOwner.IdentityResource, "Added claim 'email' to Identity Resource")]
    public async Task AddClaimAsync_NewClaim_PersistsThenInvalidatesCacheThenAudits(ClaimOwner owner, string details)
    {
        await SeedAsync(owner, ResourceName, claimTypes: "department");

        AdminMutationStatus status = await AddClaimAsync(owner, "email");

        Assert.Equal(AdminMutationStatus.Succeeded, status);
        Assert.Equal(["department", "email"], await GetClaimTypesAsync(owner));
        Assert.Equal([InvalidateStep, AuditStep], _steps);
        AssertSingleAudit(owner, AuditAction.AddClaim, AuditOutcome.Succeeded, AuditReasonCode.Succeeded, details);
    }

    [Theory]
    [InlineData(ClaimOwner.ApiResource)]
    [InlineData(ClaimOwner.ApiScope)]
    [InlineData(ClaimOwner.IdentityResource)]
    public async Task AddClaimAsync_ClaimAlreadyPresent_SucceedsWithoutAuditOrCacheInvalidation(ClaimOwner owner)
    {
        await SeedAsync(owner, ResourceName, claimTypes: "email");

        AdminMutationStatus status = await AddClaimAsync(owner, "email");

        Assert.Equal(AdminMutationStatus.Succeeded, status);
        Assert.Equal(["email"], await GetClaimTypesAsync(owner));
        Assert.Empty(_steps);
    }

    [Theory]
    [InlineData(ClaimOwner.ApiResource, "API Resource 'orders' was not found.")]
    [InlineData(ClaimOwner.ApiScope, "API Scope 'orders' was not found.")]
    [InlineData(ClaimOwner.IdentityResource, "Identity Resource 'orders' was not found.")]
    public async Task AddClaimAsync_MissingResource_AuditsNotFound(ClaimOwner owner, string details)
    {
        AdminMutationStatus status = await AddClaimAsync(owner, "email");

        Assert.Equal(AdminMutationStatus.NotFound, status);
        Assert.Equal([AuditStep], _steps);
        AssertSingleAudit(owner, AuditAction.AddClaim, AuditOutcome.Denied, AuditReasonCode.NotFound, details);
    }

    [Theory]
    [InlineData(ClaimOwner.ApiResource, "Removed claim 'email' from API Resource")]
    [InlineData(ClaimOwner.ApiScope, "Removed claim 'email' from API Scope 'orders'")]
    [InlineData(ClaimOwner.IdentityResource, "Removed claim 'email' from Identity Resource")]
    public async Task RemoveClaimAsync_ExistingClaim_RemovesOnlyItThenInvalidatesCacheThenAudits(
        ClaimOwner owner, string details)
    {
        await SeedAsync(owner, ResourceName, claimTypes: ["department", "email"]);

        AdminMutationStatus status = await RemoveClaimAsync(owner, "email");

        Assert.Equal(AdminMutationStatus.Succeeded, status);
        Assert.Equal(["department"], await GetClaimTypesAsync(owner));
        Assert.Equal([InvalidateStep, AuditStep], _steps);
        AssertSingleAudit(owner, AuditAction.RemoveClaim, AuditOutcome.Succeeded, AuditReasonCode.Succeeded, details);
    }

    [Theory]
    [InlineData(ClaimOwner.ApiResource, "API Resource 'orders' or claim 'email' was not found.")]
    [InlineData(ClaimOwner.ApiScope, "API Scope 'orders' or claim 'email' was not found.")]
    [InlineData(ClaimOwner.IdentityResource, "Claim 'email' was not found on Identity Resource 'orders'.")]
    public async Task RemoveClaimAsync_ClaimNotOnResource_AuditsNotFound(ClaimOwner owner, string details)
    {
        await SeedAsync(owner, ResourceName, claimTypes: "department");

        AdminMutationStatus status = await RemoveClaimAsync(owner, "email");

        Assert.Equal(AdminMutationStatus.NotFound, status);
        Assert.Equal(["department"], await GetClaimTypesAsync(owner));
        Assert.Equal([AuditStep], _steps);
        AssertSingleAudit(owner, AuditAction.RemoveClaim, AuditOutcome.Denied, AuditReasonCode.NotFound, details);
    }

    [Theory]
    [InlineData(ClaimOwner.ApiResource, "API Resource 'orders' or claim 'email' was not found.")]
    [InlineData(ClaimOwner.ApiScope, "API Scope 'orders' or claim 'email' was not found.")]
    [InlineData(ClaimOwner.IdentityResource, "Identity Resource 'orders' was not found.")]
    public async Task RemoveClaimAsync_MissingResource_AuditsNotFound(ClaimOwner owner, string details)
    {
        AdminMutationStatus status = await RemoveClaimAsync(owner, "email");

        Assert.Equal(AdminMutationStatus.NotFound, status);
        Assert.Equal([AuditStep], _steps);
        AssertSingleAudit(owner, AuditAction.RemoveClaim, AuditOutcome.Denied, AuditReasonCode.NotFound, details);
    }

    [Theory]
    [InlineData(ClaimOwner.ApiResource)]
    [InlineData(ClaimOwner.ApiScope)]
    [InlineData(ClaimOwner.IdentityResource)]
    public async Task AddClaimAsync_SaveFails_AuditsFailureAndRethrowsWithoutCacheInvalidation(ClaimOwner owner)
    {
        await SeedAsync(owner, ResourceName);

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            AddClaimAsync(owner, "email", new FailingSaveInterceptor()));

        Assert.Equal([AuditStep], _steps);
        AssertSingleAudit(owner, AuditAction.AddClaim, AuditOutcome.Failed, AuditReasonCode.PersistenceFailure,
            "Unexpected error (DbUpdateException)");
    }

    [Theory]
    [InlineData(ClaimOwner.ApiResource)]
    [InlineData(ClaimOwner.ApiScope)]
    [InlineData(ClaimOwner.IdentityResource)]
    public async Task RemoveClaimAsync_SaveFails_AuditsFailureAndRethrowsWithoutCacheInvalidation(ClaimOwner owner)
    {
        await SeedAsync(owner, ResourceName, claimTypes: "email");

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            RemoveClaimAsync(owner, "email", new FailingSaveInterceptor()));

        Assert.Equal([AuditStep], _steps);
        AssertSingleAudit(owner, AuditAction.RemoveClaim, AuditOutcome.Failed, AuditReasonCode.PersistenceFailure,
            "Unexpected error (DbUpdateException)");
    }

    [Theory]
    [InlineData(ClaimOwner.ApiResource, AdminMutationStatus.Conflict)]
    [InlineData(ClaimOwner.ApiScope, AdminMutationStatus.Conflict)]
    [InlineData(ClaimOwner.IdentityResource, AdminMutationStatus.ValidationFailed)]
    public async Task AddClaimAsync_DatabaseReportsDuplicate_IsRefusedWithoutCacheInvalidation(
        ClaimOwner owner, AdminMutationStatus expectedStatus)
    {
        await SeedAsync(owner, ResourceName);

        AdminMutationStatus status = await AddClaimAsync(owner, "email", CompetingAdd(owner, "email"));

        Assert.Equal(expectedStatus, status);
        Assert.Equal(["email"], await GetClaimTypesAsync(owner));
        Assert.Equal([AuditStep], _steps);
        AssertSingleAudit(owner, AuditAction.AddClaim, AuditOutcome.Denied, AuditReasonCode.NameCollision,
            "A claim type matching 'email' already exists on this resource. " +
            "Claim types that differ only in letter case may count as the same.");
    }

    [Fact]
    public async Task AddClaimAsync_DatabaseReportsDuplicate_LeavesNoPendingInsert()
    {
        await SeedAsync(ClaimOwner.ApiScope, ResourceName);
        await using ConfigurationDbContext context = CreateContext(CompetingAdd(ClaimOwner.ApiScope, "email"));

        await CreateApiScopeService(context).AddClaimAsync(ScopeName.Create(ResourceName), ClaimType.Create("email"));

        Assert.False(context.ChangeTracker.HasChanges());
    }

    [Theory]
    [InlineData("openid", "email", "'openid'" + ProtectedSuffix)]
    [InlineData("openid", "sub", "'openid'" + ProtectedSuffix)]
    [InlineData("partner", "phone_number", "'partner'" + ProtectedSuffix)]
    [InlineData("partner", "OpenID",
        "The 'openid' claim is protected and cannot be added. It is a scope, not a user claim.")]
    public async Task AddClaimAsync_ProtectedIdentityResource_DeniesWithTheMostSpecificReason(
        string resourceName, string claimType, string message)
    {
        await SeedAsync(ClaimOwner.IdentityResource, resourceName, nonEditable: true, "email", "sub");
        await using ConfigurationDbContext context = CreateContext();

        IdentityResourceEditResult result = await CreateIdentityResourceService(context)
            .AddClaimAsync(ScopeName.Create(resourceName), ClaimType.Create(claimType));

        await AssertProtectedAsync(result, AuditAction.AddClaim, resourceName, message);
    }

    [Theory]
    [InlineData("openid", "sub", "The 'sub' claim is required by the 'openid' identity resource and cannot be removed.")]
    [InlineData("openid", "email", "'openid'" + ProtectedSuffix)]
    [InlineData("partner", "sub", "'partner'" + ProtectedSuffix)]
    [InlineData("partner", "not-present", "'partner'" + ProtectedSuffix)]
    [InlineData("partner", "OpenID", "The 'openid' claim is protected and cannot be removed.")]
    public async Task RemoveClaimAsync_ProtectedIdentityResource_DeniesWithTheMostSpecificReason(
        string resourceName, string claimType, string message)
    {
        await SeedAsync(ClaimOwner.IdentityResource, resourceName, nonEditable: true, "email", "sub");
        await using ConfigurationDbContext context = CreateContext();

        IdentityResourceEditResult result = await CreateIdentityResourceService(context)
            .RemoveClaimAsync(ScopeName.Create(resourceName), ClaimType.Create(claimType));

        await AssertProtectedAsync(result, AuditAction.RemoveClaim, resourceName, message);
    }

    [Fact]
    public async Task OpenIdClaim_MissingIdentityResource_IsProtectedRatherThanNotFound()
    {
        await using ConfigurationDbContext context = CreateContext();
        IdentityResourceEditorService service = CreateIdentityResourceService(context);

        IdentityResourceEditResult added =
            await service.AddClaimAsync(ScopeName.Create("missing"), ClaimType.Create("openid"));
        IdentityResourceEditResult removed =
            await service.RemoveClaimAsync(ScopeName.Create("missing"), ClaimType.Create("openid"));

        Assert.Equal(IdentityResourceEditOutcome.Protected, added.Outcome);
        Assert.Equal(IdentityResourceEditOutcome.Protected, removed.Outcome);
        Assert.All(_auditEvents, e => Assert.Equal(AuditReasonCode.ProtectedResource, e.ReasonCode));
    }

    [Fact]
    public async Task AddClaimAsync_InvalidApiResourceInput_ReturnsFieldErrorsAndAuditsValidationFailure()
    {
        await using ConfigurationDbContext context = CreateContext();
        string overlong = new('c', ValidationConstants.MaxClaimTypeLength + 1);

        AdminMutationResult result = await CreateApiResourceService(context)
            .AddClaimAsync(new AddApiResourceClaimCommand(ScopeName.Empty, ClaimType.Create(overlong)));

        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Equal(["API Resource name is required."], result.Errors["Name"]);
        Assert.Equal([$"Claim type cannot exceed {ValidationConstants.MaxClaimTypeLength} characters."],
            result.Errors["Claim.ClaimType"]);
        Assert.Equal([AuditStep], _steps);
        AssertSingleAudit(ClaimOwner.ApiResource, AuditAction.AddClaim, AuditOutcome.Denied,
            AuditReasonCode.ValidationFailed, "API Resource claim validation failed.", targetName: string.Empty);
    }

    [Theory]
    [InlineData(ClaimOwner.ApiScope, 0)]
    [InlineData(ClaimOwner.ApiScope, ValidationConstants.MaxClaimTypeLength + 1)]
    [InlineData(ClaimOwner.IdentityResource, 0)]
    [InlineData(ClaimOwner.IdentityResource, ValidationConstants.MaxClaimTypeLength + 1)]
    public async Task AddClaimAsync_InvalidClaimType_AuditsValidationFailureWithoutSaving(
        ClaimOwner owner, int claimTypeLength)
    {
        await SeedAsync(owner, ResourceName);

        AdminMutationStatus status = await AddClaimAsync(owner, new string('c', claimTypeLength));

        Assert.Equal(AdminMutationStatus.ValidationFailed, status);
        Assert.Empty(await GetClaimTypesAsync(owner));
        Assert.Equal([AuditStep], _steps);
        AssertSingleAudit(owner, AuditAction.AddClaim, AuditOutcome.Denied,
            AuditReasonCode.ValidationFailed, "Claim type is required and must not exceed the maximum length.");
    }

    private void AssertSingleAudit(
        ClaimOwner owner,
        AuditAction action,
        AuditOutcome outcome,
        AuditReasonCode reasonCode,
        string details,
        string targetName = ResourceName)
    {
        AuditCategory category = owner switch
        {
            ClaimOwner.ApiResource => AuditCategory.ApiResource,
            ClaimOwner.ApiScope => AuditCategory.ApiScope,
            _ => AuditCategory.IdentityResource
        };

        Assert.Equal(
            new AdminAuditEvent(category, action, outcome, reasonCode, targetName, targetName, Details: details),
            Assert.Single(_auditEvents));
    }

    private async Task AssertProtectedAsync(
        IdentityResourceEditResult result, AuditAction action, string resourceName, string message)
    {
        Assert.Equal(IdentityResourceEditOutcome.Protected, result.Outcome);
        Assert.Equal(message, result.ErrorMessage);
        Assert.Equal(["email", "sub"], await GetClaimTypesAsync(ClaimOwner.IdentityResource, resourceName));
        Assert.Equal([AuditStep], _steps);
        AssertSingleAudit(ClaimOwner.IdentityResource, action, AuditOutcome.Denied,
            AuditReasonCode.ProtectedResource, message, resourceName);
    }

    private async Task<AdminMutationStatus> AddClaimAsync(
        ClaimOwner owner, string claimType, params IInterceptor[] interceptors)
    {
        await using ConfigurationDbContext context = CreateContext(interceptors);
        var name = ScopeName.Create(ResourceName);
        var claim = ClaimType.Create(claimType);

        return owner switch
        {
            ClaimOwner.ApiResource => (await CreateApiResourceService(context)
                .AddClaimAsync(new AddApiResourceClaimCommand(name, claim))).Status,
            ClaimOwner.ApiScope => (await CreateApiScopeService(context).AddClaimAsync(name, claim)).Status,
            _ => ToStatus(await CreateIdentityResourceService(context).AddClaimAsync(name, claim))
        };
    }

    private async Task<AdminMutationStatus> RemoveClaimAsync(
        ClaimOwner owner, string claimType, params IInterceptor[] interceptors)
    {
        await using ConfigurationDbContext context = CreateContext(interceptors);
        var name = ScopeName.Create(ResourceName);
        var claim = ClaimType.Create(claimType);

        return owner switch
        {
            ClaimOwner.ApiResource => (await CreateApiResourceService(context).RemoveClaimAsync(name, claim)).Status,
            ClaimOwner.ApiScope => await CreateApiScopeService(context).RemoveClaimAsync(name, claim)
                ? AdminMutationStatus.Succeeded
                : AdminMutationStatus.NotFound,
            _ => ToStatus(await CreateIdentityResourceService(context).RemoveClaimAsync(name, claim))
        };
    }

    private static AdminMutationStatus ToStatus(IdentityResourceEditResult result) => result.Outcome switch
    {
        IdentityResourceEditOutcome.Success => AdminMutationStatus.Succeeded,
        IdentityResourceEditOutcome.NotFound => AdminMutationStatus.NotFound,
        IdentityResourceEditOutcome.InvalidClaimType => AdminMutationStatus.ValidationFailed,
        _ => AdminMutationStatus.Denied
    };

    private ApiResourceEditorService CreateApiResourceService(ConfigurationDbContext context) =>
        new(context, _auditWriterMock.Object, cacheInvalidator: _cacheInvalidatorMock.Object);

    private ApiScopeEditorService CreateApiScopeService(ConfigurationDbContext context) =>
        new(context, _auditWriterMock.Object, _cacheInvalidatorMock.Object);

    private IdentityResourceEditorService CreateIdentityResourceService(ConfigurationDbContext context) =>
        new(context, _auditWriterMock.Object, _cacheInvalidatorMock.Object);

    private Task SeedAsync(ClaimOwner owner, string name, params string[] claimTypes) =>
        SeedAsync(owner, name, nonEditable: false, claimTypes);

    private async Task SeedAsync(ClaimOwner owner, string name, bool nonEditable, params string[] claimTypes)
    {
        await using ConfigurationDbContext context = CreateContext();
        context.Add<object>(owner switch
        {
            ClaimOwner.ApiResource => new ApiResource
            {
                Name = name,
                UserClaims = claimTypes.Select(type => new ApiResourceClaim { Type = type }).ToList()
            },
            ClaimOwner.ApiScope => new ApiScope
            {
                Name = name,
                UserClaims = claimTypes.Select(type => new ApiScopeClaim { Type = type }).ToList()
            },
            _ => new IdentityResource
            {
                Name = name,
                NonEditable = nonEditable,
                UserClaims = claimTypes.Select(type => new IdentityResourceClaim { Type = type }).ToList()
            }
        });
        await context.SaveChangesAsync();
    }

    private async Task<List<string>> GetClaimTypesAsync(ClaimOwner owner, string name = ResourceName)
    {
        await using ConfigurationDbContext context = CreateContext();
        IQueryable<string> claimTypes = owner switch
        {
            ClaimOwner.ApiResource => context.ApiResources
                .Where(r => r.Name == name).SelectMany(r => r.UserClaims).Select(c => c.Type),
            ClaimOwner.ApiScope => context.ApiScopes
                .Where(s => s.Name == name).SelectMany(s => s.UserClaims).Select(c => c.Type),
            _ => context.IdentityResources
                .Where(r => r.Name == name).SelectMany(r => r.UserClaims).Select(c => c.Type)
        };

        return await claimTypes.OrderBy(type => type).ToListAsync();
    }

    private ConfigurationDbContext CreateContext(params IInterceptor[] interceptors)
    {
        DbContextOptions<ConfigurationDbContext> options = new DbContextOptionsBuilder<ConfigurationDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(interceptors)
            .Options;

        return new ConfigurationDbContext(options)
        {
            StoreOptions = new ConfigurationStoreOptions()
        };
    }

    // Adds the claim through a second context after the first has checked for it, then forgets the
    // winner's audit entry and cache invalidation so tests see only the losing add.
    private BeforeSaveInterceptor CompetingAdd(ClaimOwner owner, string claimType) => new(async () =>
    {
        await AddClaimAsync(owner, claimType);
        _auditEvents.Clear();
        _steps.Clear();
    });

    private sealed class BeforeSaveInterceptor(Func<Task> action) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await action();
            return result;
        }
    }

    private sealed class FailingSaveInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            throw new DbUpdateException("Simulated save failure.");
    }
}

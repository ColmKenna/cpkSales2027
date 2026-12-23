using Duende.IdentityServer;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using Duende.IdentityServer.Validation;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Clients;

public sealed class ClientAdminServicesCharacterizationTests : IDisposable
{
    private static readonly DateTimeOffset FixedNow = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly FakeTimeProvider _timeProvider = new(FixedNow);
    private readonly List<AdminAuditEvent> _auditEvents = [];
    private readonly Mock<IAuditWriter> _auditWriterMock = new();
    private readonly Mock<IClientConfigurationValidator> _validatorMock = new();
    private readonly Mock<IConfigurationStoreCacheInvalidator> _cacheInvalidatorMock = new();

    public ClientAdminServicesCharacterizationTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        using ConfigurationDbContext context = CreateContext();
        context.Database.EnsureCreated();

        _auditWriterMock
            .Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((e, _) => _auditEvents.Add(e))
            .Returns(Task.CompletedTask);

        _validatorMock
            .Setup(v => v.ValidateAsync(It.IsAny<ClientConfigurationValidationContext>(), It.IsAny<CancellationToken>()))
            .Callback<ClientConfigurationValidationContext, CancellationToken>((ctx, _) => ctx.IsValid = true)
            .Returns(Task.CompletedTask);

        _cacheInvalidatorMock
            .Setup(c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _cacheInvalidatorMock
            .Setup(c => c.InvalidateCorsOriginsAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task CreateClientAsync_EmptyScopesInteractivePreset_FallsBackToOpenIdAndProfile()
    {
        await using (ConfigurationDbContext seedContext = CreateContext())
        {
            seedContext.IdentityResources.AddRange(
                new IdentityResource { Name = IdentityServerConstants.StandardScopes.OpenId },
                new IdentityResource { Name = IdentityServerConstants.StandardScopes.Profile });
            await seedContext.SaveChangesAsync();
        }

        await using ConfigurationDbContext context = CreateContext();
        ClientCreateService service = CreateClientCreateService(context);

        ClientCreateResult result = await service.CreateClientAsync(new ClientCreateInputModel
        {
            ClientId = "interactive-client",
            ClientName = "Interactive Client",
            SelectedPreset = ClientPresetIds.Web,
            RequirePkce = true,
            RequireClientSecret = true,
            GrantTypes = ["authorization_code"],
            RedirectUris = ["https://app.example.com/signin-oidc"],
            CorsOrigins = ["https://app.example.com"],
            AllowedScopes = []
        });

        Assert.True(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.PlaintextSecret));

        await using ConfigurationDbContext verifyContext = CreateContext();
        Client saved = await verifyContext.Clients
            .Include(c => c.AllowedScopes)
            .SingleAsync(c => c.ClientId == "interactive-client");

        Assert.Equal(
            [IdentityServerConstants.StandardScopes.OpenId, IdentityServerConstants.StandardScopes.Profile],
            saved.AllowedScopes.Select(s => s.Scope).Order(StringComparer.Ordinal).ToList());

        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync("interactive-client", It.IsAny<CancellationToken>()),
            Times.Once);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateCorsOriginsAsync(
                It.Is<IEnumerable<string>>(o => o.SequenceEqual(new[] { "https://app.example.com" })),
                It.IsAny<CancellationToken>()),
            Times.Once);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.Create, audit.Action);
        Assert.Equal(AuditOutcome.Succeeded, audit.Outcome);
    }

    [Fact]
    public async Task CreateClientAsync_EmptyScopesWhenOpenIdMissing_DeniesAndAuditsValidationFailed()
    {
        await using ConfigurationDbContext context = CreateContext();
        ClientCreateService service = CreateClientCreateService(context);

        ClientCreateResult result = await service.CreateClientAsync(new ClientCreateInputModel
        {
            ClientId = "missing-openid",
            ClientName = "Missing OpenId Client",
            SelectedPreset = ClientPresetIds.Web,
            RequirePkce = true,
            RequireClientSecret = true,
            GrantTypes = ["authorization_code"],
            AllowedScopes = []
        });

        Assert.False(result.Success);
        Assert.True(result.Errors.ContainsKey(nameof(ClientCreateInputModel.AllowedScopes)));
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ValidationFailed, audit.ReasonCode);
    }

    [Fact]
    public async Task CreateClientAsync_MachineToMachineWithEmptyScopes_SkipsDefaultScopeFallback()
    {
        await using ConfigurationDbContext context = CreateContext();
        ClientCreateService service = CreateClientCreateService(context);

        ClientCreateResult result = await service.CreateClientAsync(new ClientCreateInputModel
        {
            ClientId = "m2m-client",
            ClientName = "M2M Client",
            SelectedPreset = ClientPresetIds.MachineToMachine,
            RequirePkce = false,
            RequireClientSecret = true,
            GrantTypes = ["client_credentials"],
            AllowedScopes = []
        });

        Assert.True(result.Success);

        await using ConfigurationDbContext verifyContext = CreateContext();
        Client saved = await verifyContext.Clients
            .Include(c => c.AllowedScopes)
            .SingleAsync(c => c.ClientId == "m2m-client");
        Assert.Empty(saved.AllowedScopes);
    }

    [Fact]
    public async Task CloneClientAsync_ExistingClient_CopiesSettingsGeneratesSecretInvalidatesCachesAndAudits()
    {
        await SeedClientAsync(new Client
        {
            ClientId = "source-client",
            ClientName = "Source Client",
            Enabled = true,
            RequireClientSecret = true,
            RequirePkce = true,
            AllowedGrantTypes = [new ClientGrantType { GrantType = "authorization_code" }],
            AllowedCorsOrigins = [new ClientCorsOrigin { Origin = "https://source.example.com" }],
            AllowedScopes = [new ClientScope { Scope = "openid" }],
            ClientSecrets = [new ClientSecret { Value = "old-hash", Type = "SharedSecret", Created = FixedNow.UtcDateTime }]
        });

        await using ConfigurationDbContext context = CreateContext();
        ClientCreateService service = CreateClientCreateService(context);

        ClientCreateResult result = await service.CloneClientAsync("source-client", new ClientCreateInputModel
        {
            ClientId = "cloned-client",
            ClientName = "Cloned Client",
            Description = "Cloned description"
        });

        Assert.True(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.PlaintextSecret));

        await using ConfigurationDbContext verifyContext = CreateContext();
        Client cloned = await verifyContext.Clients
            .Include(c => c.AllowedGrantTypes)
            .Include(c => c.AllowedCorsOrigins)
            .Include(c => c.AllowedScopes)
            .Include(c => c.ClientSecrets)
            .SingleAsync(c => c.ClientId == "cloned-client");

        Assert.Equal("Cloned Client", cloned.ClientName);
        Assert.Single(cloned.ClientSecrets);
        Assert.NotEqual("old-hash", cloned.ClientSecrets[0].Value);
        Assert.Equal("Initial client secret (cloned)", cloned.ClientSecrets[0].Description);
        Assert.Equal(["https://source.example.com"], cloned.AllowedCorsOrigins.Select(o => o.Origin).ToList());

        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync("cloned-client", It.IsAny<CancellationToken>()),
            Times.Once);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateCorsOriginsAsync(
                It.Is<IEnumerable<string>>(o => o.SequenceEqual(new[] { "https://source.example.com" })),
                It.IsAny<CancellationToken>()),
            Times.Once);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.Create, audit.Action);
        Assert.Equal(AuditOutcome.Succeeded, audit.Outcome);
    }

    [Fact]
    public async Task GenerateClientSecretAsync_PastExpiration_DeniesWithValidationErrorAndSkipsCacheInvalidation()
    {
        await using ConfigurationDbContext context = CreateContext();
        ClientSecretsService service = CreateClientSecretsService(context);

        ClientSecretGenerateResult result = await service.GenerateClientSecretAsync(
            ClientId.Create("any-client"),
            "Rotation secret",
            expiration: FixedNow.UtcDateTime);

        Assert.False(result.Success);
        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Equal(["Expiration date must be in the future."], result.Errors["Expiration"]);

        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.GenerateSecret, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ValidationFailed, audit.ReasonCode);
    }

    [Fact]
    public async Task GenerateClientSecretAsync_MissingClient_DeniesWithNotFoundAuditAndSkipsCacheInvalidation()
    {
        await using ConfigurationDbContext context = CreateContext();
        ClientSecretsService service = CreateClientSecretsService(context);

        ClientSecretGenerateResult result = await service.GenerateClientSecretAsync(
            ClientId.Create("missing-client"),
            "Valid description",
            expiration: FixedNow.AddDays(30).UtcDateTime);

        Assert.False(result.Success);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.GenerateSecret, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.NotFound, audit.ReasonCode);
    }

    [Fact]
    public async Task RevokeClientSecretAsync_LastUsableSecretOnConfidentialClient_DeniesAndAudits()
    {
        await SeedClientAsync(new Client
        {
            ClientId = "confidential-client",
            ClientName = "Confidential Client",
            RequireClientSecret = true,
            ClientSecrets =
            [
                new ClientSecret { Value = "only-secret", Type = "SharedSecret", Created = FixedNow.UtcDateTime }
            ]
        });

        int secretId;
        await using (ConfigurationDbContext lookupContext = CreateContext())
            secretId = await lookupContext.Clients
                .Where(c => c.ClientId == "confidential-client")
                .SelectMany(c => c.ClientSecrets)
                .Select(s => s.Id)
                .SingleAsync();

        await using ConfigurationDbContext context = CreateContext();
        ClientSecretsService service = CreateClientSecretsService(context);

        ClientSecretRevokeResult result = await service.RevokeClientSecretAsync(
            ClientId.Create("confidential-client"),
            secretId);

        Assert.False(result.Success);
        Assert.Equal(AuditReasonCode.LastUsableSecret.Value, result.ReasonCode);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.RevokeSecret, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.LastUsableSecret, audit.ReasonCode);
        Assert.Equal("Confidential Client", audit.TargetName);
    }

    [Fact]
    public async Task ToggleClientStatusAsync_ExistingClientWithCors_InvalidatesClientAndCorsCachesAndAudits()
    {
        await SeedClientAsync(new Client
        {
            ClientId = "toggle-client",
            ClientName = "Toggle Client",
            Enabled = true,
            AllowedCorsOrigins = [new ClientCorsOrigin { Origin = "https://toggle.example.com" }]
        });

        await using ConfigurationDbContext context = CreateContext();
        ClientLifecycleService service = CreateClientLifecycleService(context);

        bool toggled = await service.ToggleClientStatusAsync(ClientId.Create("toggle-client"));

        Assert.True(toggled);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync("toggle-client", It.IsAny<CancellationToken>()),
            Times.Once);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateCorsOriginsAsync(
                It.Is<IEnumerable<string>>(o => o.SequenceEqual(new[] { "https://toggle.example.com" })),
                It.IsAny<CancellationToken>()),
            Times.Once);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.SetEnabled, audit.Action);
        Assert.Equal(AuditOutcome.Succeeded, audit.Outcome);
        Assert.Equal("Toggle Client", audit.TargetName);
        Assert.Equal("Client status changed to Disabled", audit.Details);
    }

    [Fact]
    public async Task ToggleClientStatusAsync_MissingClient_AuditsDeniedAndSkipsCacheInvalidation()
    {
        await using ConfigurationDbContext context = CreateContext();
        ClientLifecycleService service = CreateClientLifecycleService(context);

        bool toggled = await service.ToggleClientStatusAsync(ClientId.Create("missing-toggle"));

        Assert.False(toggled);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.SetEnabled, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.NotFound, audit.ReasonCode);
    }

    [Fact]
    public async Task DeleteClientAsync_EligibleDisabledClient_DeletesInvalidatesClientAndCorsCachesAndAudits()
    {
        DateTime disabledAt = FixedNow.AddDays(-ClientDeletePolicy.MinimumDisabledDaysBeforeDelete).UtcDateTime;
        await SeedClientAsync(new Client
        {
            ClientId = "delete-client",
            ClientName = "Delete Client",
            Enabled = false,
            AllowedCorsOrigins = [new ClientCorsOrigin { Origin = "https://delete.example.com" }],
            Properties =
            [
                new ClientProperty
                {
                    Key = ClientDeletePolicy.DisabledAtPropertyKey,
                    Value = disabledAt.ToString("O")
                }
            ]
        });

        await using ConfigurationDbContext context = CreateContext();
        ClientLifecycleService service = CreateClientLifecycleService(context);

        ClientDeleteResult result = await service.DeleteClientAsync(ClientId.Create("delete-client"));

        Assert.True(result.Success);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync("delete-client", It.IsAny<CancellationToken>()),
            Times.Once);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateCorsOriginsAsync(
                It.Is<IEnumerable<string>>(o => o.SequenceEqual(new[] { "https://delete.example.com" })),
                It.IsAny<CancellationToken>()),
            Times.Once);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.Delete, audit.Action);
        Assert.Equal(AuditOutcome.Succeeded, audit.Outcome);
        Assert.Equal("Delete Client", audit.TargetName);
    }

    [Fact]
    public async Task DeleteClientAsync_EnabledClient_DeniesWithClientEnabledAuditAndSkipsCacheInvalidation()
    {
        await SeedClientAsync(new Client
        {
            ClientId = "enabled-client",
            ClientName = "Enabled Client",
            Enabled = true
        });

        await using ConfigurationDbContext context = CreateContext();
        ClientLifecycleService service = CreateClientLifecycleService(context);

        ClientDeleteResult result = await service.DeleteClientAsync(ClientId.Create("enabled-client"));

        Assert.False(result.Success);
        Assert.Equal(AuditReasonCode.ClientEnabled.Value, result.ReasonCode);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.Delete, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ClientEnabled, audit.ReasonCode);
        Assert.Equal("Enabled Client", audit.TargetName);
    }

    [Fact]
    public async Task UpdateClientBasicsAsync_InvalidFields_DeniesWithCanonicalFieldKeysAndAudit()
    {
        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        AdminMutationResult result = await service.UpdateClientBasicsAsync(
            ClientId.Create("basics-client"),
            "   ",
            new string('d', ValidationConstants.MaxDescriptionLength + 1));

        Assert.False(result.Succeeded);
        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.Equal(["Client Name is required."], result.Errors["ClientName"]);
        Assert.Equal(
            [$"Description cannot exceed {ValidationConstants.MaxDescriptionLength} characters."],
            result.Errors["Description"]);

        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(AuditAction.UpdateBasics, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ValidationFailed, audit.ReasonCode);
    }

    [Fact]
    public async Task UpdateClientAuthenticationAsync_ExistingClient_InvalidatesOldAndNewOriginsAndAudits()
    {
        await SeedMachineClientAsync();
        await using ConfigurationDbContext context = CreateContext();

        AdminMutationResult result = await CreateClientDetailsService(context)
            .UpdateClientAuthenticationAsync(ClientId.Create("machine-client"), MachineAuthentication());

        Assert.True(result.Succeeded, result.ErrorMessage);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync("machine-client", It.IsAny<CancellationToken>()), Times.Once);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateCorsOriginsAsync(
                It.Is<IEnumerable<string>>(o =>
                    o.SequenceEqual(new[] { "https://old.example.com", "https://new.example.com" })),
                It.IsAny<CancellationToken>()),
            Times.Once);
        AssertAudit(AuditAction.UpdateAuthentication, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
            "Machine Client", "Updated authentication settings");
    }

    [Fact]
    public async Task UpdateClientPermissionsAsync_ExistingClient_InvalidatesOnlyTheClientAndAudits()
    {
        await SeedMachineClientAsync();
        await using ConfigurationDbContext context = CreateContext();

        AdminMutationResult result = await CreateClientDetailsService(context)
            .UpdateClientPermissionsAsync(ClientId.Create("machine-client"), ScopeSet.Empty);

        Assert.True(result.Succeeded, result.ErrorMessage);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateClientAsync("machine-client", It.IsAny<CancellationToken>()), Times.Once);
        _cacheInvalidatorMock.Verify(
            c => c.InvalidateCorsOriginsAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()),
            Times.Never);
        AssertAudit(AuditAction.UpdatePermissions, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
            "Machine Client", "Updated allowed scopes");
    }

    [Theory]
    [InlineData(true, false, "missing-client", "The requested resource was not found.")]
    [InlineData(false, false, "missing-client", "The requested resource was not found.")]
    [InlineData(true, true, "Machine Client", "Rejected by Duende")]
    [InlineData(false, true, "Machine Client", "Rejected by Duende")]
    public async Task UpdateClient_MissingOrInvalidClient_DeniesWithoutSavingAndAudits(
        bool authentication, bool clientExists, string expectedTargetName, string expectedDetails)
    {
        await SeedMachineClientAsync();
        _validatorMock
            .Setup(v => v.ValidateAsync(It.IsAny<ClientConfigurationValidationContext>(), It.IsAny<CancellationToken>()))
            .Callback<ClientConfigurationValidationContext, CancellationToken>((ctx, _) =>
                ctx.SetError("Rejected by Duende"))
            .Returns(Task.CompletedTask);
        ClientId clientId = ClientId.Create(clientExists ? "machine-client" : "missing-client");
        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        AdminMutationResult result = authentication
            ? await service.UpdateClientAuthenticationAsync(clientId, MachineAuthentication())
            : await service.UpdateClientPermissionsAsync(clientId, ScopeSet.Empty);

        Assert.Equal(clientExists ? AdminMutationStatus.ValidationFailed : AdminMutationStatus.NotFound, result.Status);
        Assert.Equal(expectedDetails, result.ErrorMessage);
        if (clientExists)
            Assert.Equal(authentication ? "GrantTypes" : "AllowedScopes", Assert.Single(result.Errors).Key);

        _cacheInvalidatorMock.VerifyNoOtherCalls();
        AssertAudit(
            authentication ? AuditAction.UpdateAuthentication : AuditAction.UpdatePermissions,
            AuditOutcome.Denied,
            clientExists ? AuditReasonCode.ValidationFailed : AuditReasonCode.NotFound,
            expectedTargetName,
            expectedDetails);
        await using ConfigurationDbContext verifyContext = CreateContext();
        Assert.Equal(["https://old.example.com"],
            await verifyContext.Clients.SelectMany(c => c.AllowedCorsOrigins).Select(o => o.Origin).ToListAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateClient_FailureAfterClientIsLoaded_AuditsTheClientName(bool authentication)
    {
        await SeedMachineClientAsync();
        _cacheInvalidatorMock
            .Setup(c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException());
        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);

        await Assert.ThrowsAsync<InvalidOperationException>(() => authentication
            ? service.UpdateClientAuthenticationAsync(ClientId.Create("machine-client"), MachineAuthentication())
            : service.UpdateClientPermissionsAsync(ClientId.Create("machine-client"), ScopeSet.Empty));

        AssertAudit(
            authentication ? AuditAction.UpdateAuthentication : AuditAction.UpdatePermissions,
            AuditOutcome.Failed,
            AuditReasonCode.PersistenceFailure,
            "Machine Client",
            "Unexpected error (InvalidOperationException)");
    }

    [Theory]
    [InlineData(false, "saved", "New Name", "Updated basic settings for client 'New Name'")]
    [InlineData(false, "missing", "New Name", "Client 'missing-client' was not found.")]
    [InlineData(false, "refused", "New Name", "Client basics validation failed.")]
    [InlineData(false, "failed", "New Name", "Unexpected error (InvalidOperationException)")]
    [InlineData(true, "saved", "Machine Client", "Updated token and consent settings")]
    [InlineData(true, "missing", "missing-client", "Client 'missing-client' was not found.")]
    [InlineData(true, "refused", "Machine Client", "Client token settings validation failed.")]
    [InlineData(true, "failed", "Machine Client", "Unexpected error (InvalidOperationException)")]
    public async Task UpdateBasicsOrTokenSettings_EveryOutcome_IsAuditedOnceAndSavedOnlyOnSuccess(
        bool tokenSettings, string outcome, string expectedTargetName, string expectedDetails)
    {
        await SeedMachineClientAsync();
        if (outcome == "refused")
            _validatorMock
                .Setup(v => v.ValidateAsync(It.IsAny<ClientConfigurationValidationContext>(), It.IsAny<CancellationToken>()))
                .Callback<ClientConfigurationValidationContext, CancellationToken>((ctx, _) => ctx.SetError("Rejected by Duende"))
                .Returns(Task.CompletedTask);
        if (outcome == "failed")
            _cacheInvalidatorMock
                .Setup(c => c.InvalidateClientAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException());
        ClientId clientId = ClientId.Create(outcome == "missing" ? "missing-client" : "machine-client");
        await using ConfigurationDbContext context = CreateContext();
        ClientDetailsService service = CreateClientDetailsService(context);
        Task<AdminMutationResult> UpdateAsync() => tokenSettings
            ? service.UpdateClientTokenSettingsAsync(clientId, new ClientTokenSettingsInputModel
            {
                AccessTokenLifetime = TokenLifetime.FromSeconds(1200),
                IdentityTokenLifetime = TokenLifetime.FromSeconds(300)
            })
            : service.UpdateClientBasicsAsync(clientId, " New Name ", null);

        if (outcome == "failed")
            await Assert.ThrowsAsync<InvalidOperationException>(UpdateAsync);
        else
        {
            AdminMutationResult result = await UpdateAsync();
            Assert.Equal(outcome switch
            {
                "saved" => AdminMutationStatus.Succeeded,
                "missing" => AdminMutationStatus.NotFound,
                _ => AdminMutationStatus.ValidationFailed
            }, result.Status);
            if (outcome == "refused")
                Assert.Equal("Rejected by Duende",
                    Assert.Single(result.Errors[tokenSettings ? "AccessTokenLifetime" : "ClientName"]));
        }

        (AuditOutcome auditOutcome, AuditReasonCode reason) = outcome switch
        {
            "saved" => (AuditOutcome.Succeeded, AuditReasonCode.Succeeded),
            "missing" => (AuditOutcome.Denied, AuditReasonCode.NotFound),
            "refused" => (AuditOutcome.Denied, AuditReasonCode.ValidationFailed),
            _ => (AuditOutcome.Failed, AuditReasonCode.PersistenceFailure)
        };
        AssertAudit(tokenSettings ? AuditAction.UpdateTokenSettings : AuditAction.UpdateBasics,
            auditOutcome, reason, expectedTargetName, expectedDetails);
        AdminAuditEvent audit = _auditEvents[0];
        Assert.Equal(clientId.Value, audit.TargetId);
        bool hasValues = tokenSettings && outcome == "saved";
        Assert.Equal(hasValues ? 3600 : (int?)null, (audit.OldValues as ClientTokenSettingsAuditValue)?.AccessTokenLifetime.Seconds);
        Assert.Equal(hasValues ? 1200 : (int?)null, (audit.NewValues as ClientTokenSettingsAuditValue)?.AccessTokenLifetime.Seconds);

        await using ConfigurationDbContext verifyContext = CreateContext();
        Client stored = await verifyContext.Clients.SingleAsync();
        bool saved = outcome is "saved" or "failed";
        Assert.Equal(saved && !tokenSettings ? "New Name" : "Machine Client", stored.ClientName);
        Assert.Equal(saved && tokenSettings ? 1200 : 3600, stored.AccessTokenLifetime);
    }

    private void AssertAudit(
        AuditAction action, AuditOutcome outcome, AuditReasonCode reason, string targetName, string details)
    {
        AdminAuditEvent audit = Assert.Single(_auditEvents);
        Assert.Equal(
            (action, outcome, reason, targetName, details),
            (audit.Action, audit.Outcome, audit.ReasonCode, audit.TargetName, audit.Details));
    }

    private static ClientAuthenticationInputModel MachineAuthentication() => new()
    {
        GrantTypes = ["client_credentials"],
        RequireClientSecret = true,
        CorsOrigins = ["https://new.example.com"]
    };

    private Task SeedMachineClientAsync() => SeedClientAsync(new Client
    {
        ClientId = "machine-client",
        ClientName = "Machine Client",
        RequireClientSecret = true,
        AllowedGrantTypes = [new ClientGrantType { GrantType = "client_credentials" }],
        AllowedCorsOrigins = [new ClientCorsOrigin { Origin = "https://old.example.com" }],
        ClientSecrets = [new ClientSecret { Value = "hash", Type = "SharedSecret", Created = FixedNow.UtcDateTime }]
    });

    private ConfigurationDbContext CreateContext()
    {
        DbContextOptions<ConfigurationDbContext> options = new DbContextOptionsBuilder<ConfigurationDbContext>()
            .UseSqlite(_connection)
            .Options;

        return new ConfigurationDbContext(options)
        {
            StoreOptions = new ConfigurationStoreOptions()
        };
    }

    private async Task SeedClientAsync(Client client)
    {
        await using ConfigurationDbContext seedContext = CreateContext();
        seedContext.Clients.Add(client);
        await seedContext.SaveChangesAsync();
    }

    private ClientCreateService CreateClientCreateService(ConfigurationDbContext context) =>
        new(context, _auditWriterMock.Object, _validatorMock.Object, _cacheInvalidatorMock.Object, _timeProvider);

    private ClientDetailsService CreateClientDetailsService(ConfigurationDbContext context) =>
        new(context, _auditWriterMock.Object, _validatorMock.Object, _timeProvider, _cacheInvalidatorMock.Object);

    private ClientSecretsService CreateClientSecretsService(ConfigurationDbContext context) =>
        new(context, _auditWriterMock.Object, _timeProvider, _cacheInvalidatorMock.Object);

    private ClientLifecycleService CreateClientLifecycleService(ConfigurationDbContext context) =>
        new(context, _auditWriterMock.Object, _timeProvider, _cacheInvalidatorMock.Object);
}

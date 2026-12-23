using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Models;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Validation;
using Microsoft.Extensions.DependencyInjection;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;
using ClientGrantType = Duende.IdentityServer.EntityFramework.Entities.ClientGrantType;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

/// <summary>
///     The client pages use several services in one request. They share the request's database context, so each
///     one sees what another has just changed.
/// </summary>
public sealed class ClientServiceRegistrationTests : IDisposable
{
    private readonly AdminWebFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Should_SeeTheChange_When_AnotherClientServiceMadeItInTheSameRequest()
    {
        var clientId = ClientId.Create("shared-context-client");
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.Clients.Add(new Client
            {
                ClientId = clientId,
                ClientName = "Before",
                Enabled = true,
                AllowedGrantTypes = [new ClientGrantType { GrantType = GrantType.ClientCredentials }]
            });
            await configDb.SaveChangesAsync();

            IClientOverviewService overview = sp.GetRequiredService<IClientOverviewService>();
            Assert.True(await sp.GetRequiredService<IClientLifecycleService>().ToggleClientStatusAsync(clientId));
            Assert.True((await sp.GetRequiredService<IClientSecretsService>()
                .GenerateClientSecretAsync(clientId, "secret")).Success);
            AdminMutationResult renamed = await overview.UpdateClientBasicsAsync(clientId, "After", null);
            Assert.True(renamed.Succeeded, renamed.ErrorMessage);

            ClientDetailsModel? details = await overview.GetClientDetailsAsync(clientId);

            Assert.NotNull(details);
            Assert.False(details.Enabled);
            Assert.Equal("After", details.ClientName);
            Assert.Equal(1, details.SecretsCount);
        });
    }

    [Fact]
    public async Task Should_ResolveDifferentInstances_When_RequestedInSeparateScopes()
    {
        IClientOverviewService? first = null;

        await _factory.RunInScopeAsync(sp =>
        {
            first = sp.GetRequiredService<IClientOverviewService>();
            return Task.CompletedTask;
        });

        await _factory.RunInScopeAsync(sp =>
        {
            var second = sp.GetRequiredService<IClientOverviewService>();
            Assert.NotSame(first, second);
            return Task.CompletedTask;
        });
    }
}

using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ClientModel = Duende.IdentityServer.Models.Client;
using IdentityResourceModel = Duende.IdentityServer.Models.IdentityResource;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

/// <summary>Seeds <see cref="ConfigurationDbContext" /> entities for admin integration tests.</summary>
internal static class ConfigurationDbTestExtensions
{
    internal static async Task SeedStandardIdentityScopesAsync(this WebApplicationFactory<Program> factory)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ConfigurationDbContext configDb = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        if (!await configDb.IdentityResources.AnyAsync(resource => resource.Name == "openid"))
        {
            configDb.IdentityResources.Add(new IdentityResourceModel("openid", ["sub"]).ToEntity());
            configDb.IdentityResources.Add(new IdentityResourceModel("profile", ["name"]).ToEntity());
            await configDb.SaveChangesAsync();
        }
    }

    internal static async Task SeedClientsAsync(
        this WebApplicationFactory<Program> factory,
        params ClientModel[] clients)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ConfigurationDbContext configDb = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        foreach (ClientModel client in clients) configDb.Clients.Add(client.ToEntity());
        await configDb.SaveChangesAsync();
    }

    internal static async Task SeedClientsAsync(
        this WebApplicationFactory<Program> factory,
        params Client[] clients)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ConfigurationDbContext configDb = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        configDb.Clients.AddRange(clients);
        await configDb.SaveChangesAsync();
    }

    internal static async Task SeedApiScopesAsync(
        this WebApplicationFactory<Program> factory,
        params ApiScope[] scopes)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ConfigurationDbContext configDb = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        configDb.ApiScopes.AddRange(scopes);
        await configDb.SaveChangesAsync();
    }

    internal static async Task SeedApiResourcesAsync(
        this WebApplicationFactory<Program> factory,
        params ApiResource[] resources)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ConfigurationDbContext configDb = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        configDb.ApiResources.AddRange(resources);
        await configDb.SaveChangesAsync();
    }

    internal static async Task SeedIdentityResourcesAsync(
        this WebApplicationFactory<Program> factory,
        params IdentityResource[] resources)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ConfigurationDbContext configDb = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        configDb.IdentityResources.AddRange(resources);
        await configDb.SaveChangesAsync();
    }
}

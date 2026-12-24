using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Models;
using IdentityServerProject.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Accounts;

public sealed class RoleMembersTests
{
    private const string Manager = "manager@example.com";
    private const string RedirectUri = "https://localhost/Account/Manage";
    private const string Members = "/api/role-members?role=Reps";

    [Fact]
    public async Task Should_ListOnlyActiveMembersToCurrentReaders_When_TheRoleIsReadable()
    {
        using var site = new AccountSite(("RoleDirectories:0:Role", "Reps"), ("RoleDirectories:0:ReadableBy", "Managers"));
        string managerId = await site.CreateUserAsync(Manager);
        string aoife = await CreateMemberAsync(site, "aoife@example.com", "Aoife Byrne");
        string unnamed = await CreateMemberAsync(site, "brian@example.com", null);
        string suspended = await CreateMemberAsync(site, "suspended@example.com", "Suspended");
        await CreateMemberAsync(site, "unconfirmed@example.com", "Unconfirmed", isConfirmed: false);
        await AddRoleAsync(site, managerId, "Managers");
        await site.WithUsersAsync(async users =>
            await users.SetLockoutEndDateAsync((await users.FindByIdAsync(suspended))!, DateTimeOffset.MaxValue));
        using HttpClient client = await SignInAsync(site);

        using HttpResponseMessage response = await client.GetAsync(Members);
        JsonElement[] members = (await response.Content.ReadFromJsonAsync<JsonElement[]>())!;

        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal([aoife, unnamed], members.Select(member => member.GetProperty("sub").GetString()));
        Assert.Equal("Aoife Byrne", members[0].GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, members[1].GetProperty("name").ValueKind);
        Assert.Equal("brian@example.com", members[1].GetProperty("email").GetString());

        // Only the configured role can be read, and only while the caller still holds the role that may.
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(client, "/api/role-members?role=Managers"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(client, "/api/role-members"));
        await site.WithUsersAsync(async users =>
            await users.RemoveFromRoleAsync((await users.FindByIdAsync(managerId))!, "Managers"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(client, Members));
    }

    [Fact]
    public async Task Should_RefuseEveryone_When_NothingIsConfigured()
    {
        using var site = new AccountSite();
        string managerId = await site.CreateUserAsync(Manager);
        await AddRoleAsync(site, managerId, "Managers");
        await AddRoleAsync(site, managerId, "Reps");
        using HttpClient client = await SignInAsync(site);
        using HttpClient anonymous = site.CreateClient();

        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(client, Members));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(anonymous, Members));
    }

    private static async Task<HttpStatusCode> StatusOfAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.GetAsync(path);
        return response.StatusCode;
    }

    private static async Task<string> CreateMemberAsync(
        AccountSite site, string email, string? fullName, bool isConfirmed = true)
    {
        string id = await site.CreateUserAsync(email, isConfirmed);
        await site.WithUsersAsync(async users =>
        {
            ApplicationUser user = (await users.FindByIdAsync(id))!;
            user.FullName = fullName;
            return await users.UpdateAsync(user);
        });
        await AddRoleAsync(site, id, "Reps");
        return id;
    }

    private static async Task AddRoleAsync(AccountSite site, string userId, string role)
    {
        await using (AsyncServiceScope scope = site.Services.CreateAsyncScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            if (!await roles.RoleExistsAsync(role))
                Assert.True((await roles.CreateAsync(new IdentityRole(role))).Succeeded);
        }

        Assert.True((await site.WithUsersAsync(async users =>
            await users.AddToRoleAsync((await users.FindByIdAsync(userId))!, role))).Succeeded);
    }

    private static async Task<HttpClient> SignInAsync(AccountSite site)
    {
        await using (AsyncServiceScope scope = site.Services.CreateAsyncScope())
            await SeedData.SeedClientsAndResourcesAsync(
                scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>(), [], TokenLifetimes.Default);
        await site.AddClientAsync(new Client
        {
            ClientId = "staff",
            AllowedGrantTypes = GrantTypes.Code,
            RequirePkce = false,
            RequireClientSecret = false,
            RedirectUris = { RedirectUri },
            AllowedScopes = { "openid", "roles", "api" }
        });
        using Browser browser = site.OpenBrowser();
        await browser.SignInAsync(Manager);
        await browser.OpenAsync(
            $"/connect/authorize?client_id=staff&response_type=code&scope=openid%20api%20roles&redirect_uri={RedirectUri}");
        HttpClient client = site.CreateClient();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = GrantType.AuthorizationCode,
            ["client_id"] = "staff",
            ["code"] = QueryHelpers.ParseQuery(browser.Location[browser.Location.IndexOf('?')..])["code"].ToString(),
            ["redirect_uri"] = RedirectUri
        });
        using HttpResponseMessage response = await client.PostAsync("/connect/token", content);
        response.EnsureSuccessStatusCode();
        JsonElement tokens = await response.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", tokens.GetProperty("access_token").GetString());
        return client;
    }
}

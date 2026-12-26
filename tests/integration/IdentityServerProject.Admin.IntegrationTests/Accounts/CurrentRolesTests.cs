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

public sealed class CurrentRolesTests
{
    private const string Email = "staff@example.com";
    private const string Role = "Sales Manager";
    private const string RedirectUri = "https://localhost/Account/Manage";

    [Fact]
    public async Task Should_RecheckMembershipAndSuspension_When_ReusingOneAccessToken()
    {
        using var site = new AccountSite();
        string id = await site.CreateUserAsync(Email);
        await using (AsyncServiceScope scope = site.Services.CreateAsyncScope())
        {
            IServiceProvider services = scope.ServiceProvider;
            await SeedData.SeedClientsAndResourcesAsync(
                services.GetRequiredService<ConfigurationDbContext>(), [], TokenLifetimes.Default);
            var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
            Assert.True((await roles.CreateAsync(new IdentityRole(Role))).Succeeded);
        }

        await site.AddClientAsync(new Client
        {
            ClientId = "staff",
            AllowedGrantTypes = GrantTypes.Code,
            RequirePkce = false,
            RequireClientSecret = false,
            RedirectUris = { RedirectUri },
            AllowedScopes = { "openid", "roles", "api" }
        });
        Assert.True((await site.WithUsersAsync(async users =>
            await users.AddToRoleAsync((await users.FindByIdAsync(id))!, Role))).Succeeded);

        using Browser browser = site.OpenBrowser();
        await browser.SignInAsync(Email);
        Assert.Equal(HttpStatusCode.Unauthorized, await browser.StatusOfAsync("/api/me/roles"));
        using HttpClient withoutRoles = site.CreateClient();
        withoutRoles.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", await IssueTokenAsync(browser, withoutRoles, "openid api"));
        using HttpResponseMessage refused = await withoutRoles.GetAsync("/api/me/roles");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        using HttpClient client = site.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", await IssueTokenAsync(browser, client, "openid api roles"));

        using HttpResponseMessage initial = await client.GetAsync("/api/me/roles");
        initial.EnsureSuccessStatusCode();
        Assert.True(initial.Headers.CacheControl?.NoStore);
        JsonElement profile = await initial.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, profile.GetProperty("sub").GetString());
        Assert.Equal(Email, profile.GetProperty("email").GetString());
        Assert.True(profile.TryGetProperty("name", out _));
        Assert.Equal(Role, Assert.Single(profile.GetProperty("roles").EnumerateArray()).GetString());

        Assert.True((await site.WithUsersAsync(async users =>
            await users.RemoveFromRoleAsync((await users.FindByIdAsync(id))!, Role))).Succeeded);
        JsonElement changed = await client.GetFromJsonAsync<JsonElement>("/api/me/roles");
        Assert.Empty(changed.GetProperty("roles").EnumerateArray());

        Assert.True((await site.WithUsersAsync(async users =>
            await users.SetLockoutEndDateAsync((await users.FindByIdAsync(id))!, DateTimeOffset.MaxValue))).Succeeded);
        using HttpResponseMessage suspended = await client.GetAsync("/api/me/roles");
        Assert.Equal(HttpStatusCode.Forbidden, suspended.StatusCode);
        Assert.DoesNotContain(Role, await suspended.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Should_GiveSameLoginError_When_UnknownIncorrectOrSuspended()
    {
        using var site = new AccountSite();
        string id = await site.CreateUserAsync(Email);
        using Browser browser = site.OpenBrowser();
        await browser.SignInAsync("unknown@example.com");
        string expected = browser.Page.QuerySelector("[role=alert]")!.TextContent;
        Assert.Contains("Invalid username or password", expected);
        await browser.SignInAsync(Email, "Incorrect1!");
        Assert.Equal(expected, browser.Page.QuerySelector("[role=alert]")!.TextContent);
        Assert.True((await site.WithUsersAsync(async users =>
            await users.SetLockoutEndDateAsync((await users.FindByIdAsync(id))!, DateTimeOffset.MaxValue))).Succeeded);
        await browser.SignInAsync(Email);
        Assert.Equal(expected, browser.Page.QuerySelector("[role=alert]")!.TextContent);
        Assert.Equal(HttpStatusCode.Redirect, await browser.StatusOfAsync("/Account/Manage"));
    }

    private static async Task<string> IssueTokenAsync(Browser browser, HttpClient client, string scopes)
    {
        await browser.OpenAsync($"/connect/authorize?client_id=staff&response_type=code&scope={Uri.EscapeDataString(scopes)}&redirect_uri={RedirectUri}");
        Assert.StartsWith("/Account/Manage?", browser.Location);
        string code = QueryHelpers.ParseQuery(browser.Location[browser.Location.IndexOf('?')..])["code"].ToString();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = GrantType.AuthorizationCode,
            ["client_id"] = "staff",
            ["code"] = code,
            ["redirect_uri"] = RedirectUri
        });
        using HttpResponseMessage response = await client.PostAsync("/connect/token", content);
        response.EnsureSuccessStatusCode();
        JsonElement tokens = await response.Content.ReadFromJsonAsync<JsonElement>();
        return tokens.GetProperty("access_token").GetString()!;
    }
}

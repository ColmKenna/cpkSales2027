using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Duende.IdentityServer.EntityFramework.DbContexts;
using IdentityServerProject.Data;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Accounts;

/// <summary>An app that people install, seeded from configuration as the tablet's is.</summary>
public sealed class NativeClientTests
{
    private const string Email = "rep@example.com";
    private const string RedirectUri = "com.example.app:/signin";
    private const string Verifier = "a-verifier-that-is-long-enough-to-be-accepted-1234567890";

    [Fact]
    public async Task Should_SignInWithoutASecret_When_TheAppProvesItStarted()
    {
        using var site = new AccountSite();
        using HttpClient client = site.CreateClient();
        string code = await AuthorizeAsync(site);

        using HttpResponseMessage unproven = await RequestAsync(client, Exchange(code, "another-verifier-that-is-also-long-enough-1234567890"));
        Assert.Equal(HttpStatusCode.BadRequest, unproven.StatusCode);

        using HttpResponseMessage response = await RequestAsync(client, Exchange(await AuthorizeAsync(site, seed: false), Verifier));
        JsonElement tokens = await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();

        // The API asks this for the staff roles of whoever calls it.
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", tokens.GetProperty("access_token").GetString());
        using HttpResponseMessage roles = await client.GetAsync("/api/me/roles");
        Assert.Equal(HttpStatusCode.OK, roles.StatusCode);
    }

    [Fact]
    public async Task Should_RefuseARefreshToken_When_ItWasUsedBefore()
    {
        using var site = new AccountSite();
        using HttpClient client = site.CreateClient();
        using HttpResponseMessage signedIn = await RequestAsync(client, Exchange(await AuthorizeAsync(site), Verifier));
        string first = await RefreshTokenOfAsync(signedIn);

        using HttpResponseMessage renewed = await RequestAsync(client, Refresh(first));
        Assert.NotEqual(first, await RefreshTokenOfAsync(renewed));

        using HttpResponseMessage reused = await RequestAsync(client, Refresh(first));
        Assert.Equal(HttpStatusCode.BadRequest, reused.StatusCode);
        Assert.Contains("invalid_grant", await reused.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Should_RefuseARefreshToken_When_TheAppRevokedItAtSignOut()
    {
        using var site = new AccountSite();
        using HttpClient client = site.CreateClient();
        using HttpResponseMessage signedIn = await RequestAsync(client, Exchange(await AuthorizeAsync(site), Verifier));
        string token = await RefreshTokenOfAsync(signedIn);

        using HttpResponseMessage revoked = await RequestAsync(
            client, new() { ["token"] = token, ["token_type_hint"] = "refresh_token" }, "/connect/revocation");
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);

        using HttpResponseMessage renewed = await RequestAsync(client, Refresh(token));
        Assert.Equal(HttpStatusCode.BadRequest, renewed.StatusCode);
    }

    private static async Task<string> AuthorizeAsync(AccountSite site, bool seed = true)
    {
        if (seed)
        {
            await site.CreateUserAsync(Email);
            IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Seed:NativeClients:app:DisplayName"] = "App",
                ["Seed:NativeClients:app:RedirectUri"] = RedirectUri
            }).Build();
            await using AsyncServiceScope scope = site.Services.CreateAsyncScope();
            await SeedData.SeedClientsAndResourcesAsync(
                scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>(),
                [.. Config.NativeClients(SeedNativeClientSpec.FromConfiguration(configuration), TokenLifetimes.Default)]);
        }

        using Browser browser = site.OpenBrowser();
        await browser.SignInAsync(Email);
        string challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));
        string address = QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = "app",
            ["response_type"] = "code",
            ["scope"] = "openid profile roles api offline_access",
            ["redirect_uri"] = RedirectUri,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256"
        });
        return await browser.CodeSentToAsync(address, RedirectUri);
    }

    private static Dictionary<string, string> Exchange(string code, string verifier) => new()
    {
        ["grant_type"] = "authorization_code",
        ["code"] = code,
        ["redirect_uri"] = RedirectUri,
        ["code_verifier"] = verifier
    };

    private static Dictionary<string, string> Refresh(string token) => new()
    {
        ["grant_type"] = "refresh_token",
        ["refresh_token"] = token
    };

    private static async Task<HttpResponseMessage> RequestAsync(
        HttpClient client, Dictionary<string, string> form, string address = "/connect/token")
    {
        using var content = new FormUrlEncodedContent(form.Append(new("client_id", "app")));
        return await client.PostAsync(address, content);
    }

    private static async Task<string> RefreshTokenOfAsync(HttpResponseMessage response) =>
        (await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>())
        .GetProperty("refresh_token").GetString()!;
}

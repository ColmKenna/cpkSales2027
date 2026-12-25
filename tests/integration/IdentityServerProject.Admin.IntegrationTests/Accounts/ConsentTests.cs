using System.Net;
using System.Text.Json;
using Duende.IdentityServer.Models;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using StandardScopes = Duende.IdentityServer.Models.IdentityResources;

namespace IdentityServerProject.Admin.IntegrationTests.Accounts;

/// <summary>Signs in to an application whose users decide what it may use.</summary>
public sealed class ConsentTests : IAsyncLifetime
{
    private const string Email = "alice@example.com";
    private const string ClientId = "partner";

    // Any page works, because the tests only read the address that the application would receive.
    private const string RedirectUri = "https://localhost/Account/Manage";

    private const string SignInRequest =
        $"/connect/authorize?client_id={ClientId}&response_type=code&scope=openid%20email%20phone%20offline_access&redirect_uri={RedirectUri}";

    private readonly AccountSite _site = new();

    public async ValueTask InitializeAsync()
    {
        await _site.CreateUserAsync(Email);
        await _site.AddClientAsync(
            new Client
            {
                ClientId = ClientId,
                ClientName = "Partner Portal",
                AllowedGrantTypes = GrantTypes.Code,
                RequirePkce = false,
                RequireClientSecret = false,
                RequireConsent = true,
                AllowOfflineAccess = true,
                RedirectUris = { RedirectUri },
                AllowedScopes = { "openid", "email", "phone", "orders" }
            },
            new StandardScopes.OpenId(),
            new StandardScopes.Email { Emphasize = false },
            new StandardScopes.Phone { Emphasize = true });
        await _site.AddApiScopesAsync(new ApiScope("orders", "Orders"));
    }

    public ValueTask DisposeAsync()
    {
        _site.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Should_GiveOnlyWhatTheUserLeftSelected_When_Allowed()
    {
        using Browser browser = await OpenConsentPageAsync();
        browser.Clear("Your email address");
        browser.Clear("Stay signed in");

        await browser.PressAsync("Allow");

        using HttpClient application = _site.CreateClient();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = GrantType.AuthorizationCode,
            ["client_id"] = ClientId,
            ["code"] = AnswerToApplication(browser)["code"].ToString(),
            ["redirect_uri"] = RedirectUri
        });
        using HttpResponseMessage response = await application.PostAsync("/connect/token", content);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument tokens = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("openid phone", tokens.RootElement.GetProperty("scope").GetString());
        Assert.False(tokens.RootElement.TryGetProperty("refresh_token", out _));
    }

    [Fact]
    public async Task Should_FollowTheScopeSettings_When_Asking()
    {
        using Browser browser = await OpenConsentPageAsync();

        Assert.Equal("Allow Partner Portal?", browser.Page.QuerySelector("h1")?.TextContent);
        Assert.Contains("Stay signed in", browser.Text);
        Assert.Equal(["openid"], browser.Page.QuerySelectorAll("input[name=scopes][disabled]").Select(input => input.GetAttribute("value")));
        Assert.Equal(["Your phone number"], browser.Page.QuerySelectorAll("label strong").Select(name => name.TextContent));
        Assert.Null(browser.Page.QuerySelector("#auth-error"));
        var fieldset = browser.Page.QuerySelector("fieldset.requested-permissions");
        Assert.NotNull(fieldset);
        Assert.False(fieldset.HasAttribute("aria-describedby"));
        Assert.All(browser.Page.QuerySelectorAll("input[name=scopes]"), input =>
        {
            Assert.False(input.HasAttribute("aria-invalid"));
            Assert.False(input.HasAttribute("aria-describedby"));
        });
    }

    [Fact]
    public async Task Should_LinkScopeValidationError_When_AllowedWithNoPermissions()
    {
        using Browser browser = await OpenConsentPageAsync(
            $"/connect/authorize?client_id={ClientId}&response_type=code&scope=orders&redirect_uri={RedirectUri}");

        browser.Clear("Orders");
        await browser.PressAsync("Allow");

        Assert.StartsWith("/consent?", browser.Location);
        var alert = browser.Page.QuerySelector("#auth-error[role=alert]");
        Assert.NotNull(alert);
        Assert.Contains("Choose at least one permission", alert.TextContent);

        var fieldset = browser.Page.QuerySelector("fieldset.requested-permissions");
        Assert.NotNull(fieldset);
        Assert.Equal("auth-error", fieldset.GetAttribute("aria-describedby"));
        Assert.False(fieldset.HasAttribute("aria-invalid"));

        var checkbox = Assert.Single(browser.Page.QuerySelectorAll("input[name=scopes]"));
        Assert.Equal("true", checkbox.GetAttribute("aria-invalid"));
        Assert.Equal("auth-error", checkbox.GetAttribute("aria-describedby"));
    }

    [Fact]
    public async Task Should_TellTheApplication_When_Denied()
    {
        using Browser browser = await OpenConsentPageAsync();

        await browser.PressAsync("Deny");

        Assert.Equal("access_denied", AnswerToApplication(browser)["error"]);
    }

    private async Task<Browser> OpenConsentPageAsync(string signInRequest = SignInRequest)
    {
        Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(Email);
        await browser.OpenAsync(signInRequest);
        Assert.StartsWith("/consent?", browser.Location);
        return browser;
    }

    private static Dictionary<string, StringValues> AnswerToApplication(Browser browser)
    {
        Assert.StartsWith("/Account/Manage?", browser.Location);
        return QueryHelpers.ParseQuery(browser.Location[browser.Location.IndexOf('?')..]);
    }
}

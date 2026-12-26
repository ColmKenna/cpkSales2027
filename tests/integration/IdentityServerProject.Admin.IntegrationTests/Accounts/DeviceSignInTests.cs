using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text.Json;
using Duende.IdentityServer.Models;
using Microsoft.Extensions.Time.Testing;
using StandardScopes = Duende.IdentityServer.Models.IdentityResources;

namespace IdentityServerProject.Admin.IntegrationTests.Accounts;

/// <summary>A device without a browser shows a code, and its owner approves it in a browser somewhere else.</summary>
public sealed class DeviceSignInTests : IAsyncLifetime
{
    private const string Email = "alice@example.com";
    private const string ClientId = "tv";
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly AccountSite _site;
    private string _userId = string.Empty;

    public DeviceSignInTests() => _site = new AccountSite { Clock = _clock };

    public async ValueTask InitializeAsync()
    {
        _userId = await _site.CreateUserAsync(Email);
        await _site.AddClientAsync(DeviceClient(), new StandardScopes.OpenId(), new StandardScopes.Email());
        await _site.AddApiScopesAsync(new ApiScope("orders", "Orders"));
    }

    public ValueTask DisposeAsync()
    {
        _site.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Should_SignInTheDevice_When_ItsLinkIsOpenedAndAllowed()
    {
        using HttpClient device = _site.CreateClient();
        DeviceCode code = await RequestCodeAsync(device);
        using Browser browser = _site.OpenBrowser();

        // The link asks for a sign-in first, then continues to the request.
        await browser.OpenAsync(code.LinkWithCode);
        Assert.StartsWith("/Account/Login", browser.Location);
        await browser.PressAsync("Sign in", ("Input.Username", Email), ("Input.Password", AccountSite.Password));

        AssertHeadingAndTitle("Connect Living room TV?", browser);
        Assert.Contains(code.UserCode, browser.Text);
        Assert.Contains(Email, browser.Text);
        browser.Clear("Your email address");
        await browser.PressAsync("Allow");

        AssertHeadingAndTitle("Device connected", browser);
        (HttpStatusCode status, JsonElement tokens) = await RequestTokensAsync(device, code);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(_userId, new JwtSecurityToken(tokens.GetProperty("id_token").GetString()).Subject);
        Assert.Equal("openid offline_access", tokens.GetProperty("scope").GetString());
        Assert.False(string.IsNullOrEmpty(tokens.GetProperty("refresh_token").GetString()));
    }

    [Fact]
    public async Task Should_FindTheRequest_When_TheCodeIsTypedInGroups()
    {
        using HttpClient device = _site.CreateClient();
        DeviceCode code = await RequestCodeAsync(device);
        using Browser browser = await OpenSignedInBrowserAsync();

        await browser.OpenAsync(code.Link);
        AssertHeadingAndTitle("Connect a device", browser);
        var codeInput = browser.Page.QuerySelector("#user-code");
        Assert.NotNull(codeInput);
        Assert.Null(browser.Page.QuerySelector("#auth-error"));
        Assert.Equal("true", codeInput.GetAttribute("aria-required"));
        Assert.False(codeInput.HasAttribute("aria-invalid"));
        Assert.False(codeInput.HasAttribute("aria-describedby"));
        await browser.PressAsync("Continue", ("userCode", $" {code.UserCode[..3]}-{code.UserCode[3..6]} {code.UserCode[6..]}"));

        AssertHeadingAndTitle("Connect Living room TV?", browser);
    }

    [Fact]
    public async Task Should_RefuseTheDevice_When_Denied()
    {
        using HttpClient device = _site.CreateClient();
        DeviceCode code = await RequestCodeAsync(device);
        using Browser browser = await OpenSignedInBrowserAsync();
        await browser.OpenAsync(code.LinkWithCode);

        await browser.PressAsync("Deny");

        AssertHeadingAndTitle("Device not connected", browser);
        await AssertTokensAreRefusedAsync(device, code, "access_denied");
    }

    [Fact]
    public async Task Should_LeaveTheDeviceWaiting_When_TheRequestIsOnlyViewed()
    {
        using HttpClient device = _site.CreateClient();
        DeviceCode code = await RequestCodeAsync(device);
        using Browser browser = await OpenSignedInBrowserAsync();

        await browser.OpenAsync(code.LinkWithCode);

        await AssertTokensAreRefusedAsync(device, code, "authorization_pending");
    }

    [Fact]
    public async Task Should_AskForTheCodeAgain_When_ItIsUnknown()
    {
        using Browser browser = await OpenSignedInBrowserAsync();

        await browser.OpenAsync("/device?userCode=not-a-code");

        AssertCodeWasNotAccepted(browser);
    }

    [Fact]
    public async Task Should_KeepTheFirstAnswer_When_TheCodeIsAnsweredTwice()
    {
        using HttpClient device = _site.CreateClient();
        DeviceCode code = await RequestCodeAsync(device);
        using Browser first = await OpenSignedInBrowserAsync();
        using Browser second = await OpenSignedInBrowserAsync();
        await first.OpenAsync(code.LinkWithCode);
        await second.OpenAsync(code.LinkWithCode);
        await first.PressAsync("Deny");

        await second.PressAsync("Allow");

        AssertCodeWasNotAccepted(second);
        await AssertTokensAreRefusedAsync(device, code, "access_denied");
    }

    [Fact]
    public async Task Should_AskForTheCodeAgain_When_ItExpiresBeforeItIsAllowed()
    {
        using HttpClient device = _site.CreateClient();
        DeviceCode code = await RequestCodeAsync(device);
        using Browser browser = await OpenSignedInBrowserAsync();
        await browser.OpenAsync(code.LinkWithCode);
        _clock.Advance(TimeSpan.FromSeconds(code.ExpiresIn + 1));

        await browser.PressAsync("Allow");

        AssertCodeWasNotAccepted(browser);
    }

    [Fact]
    public async Task Should_LinkScopeValidationError_When_AllowedWithNoPermissions()
    {
        using HttpClient device = _site.CreateClient();
        DeviceCode code = await RequestCodeAsync(device, "orders");
        using Browser browser = await OpenSignedInBrowserAsync();
        await browser.OpenAsync(code.LinkWithCode);

        var initialFieldset = browser.Page.QuerySelector("fieldset.requested-permissions");
        Assert.NotNull(initialFieldset);
        Assert.Null(browser.Page.QuerySelector("#auth-error"));
        Assert.False(initialFieldset.HasAttribute("aria-describedby"));
        var initialCheckbox = Assert.Single(browser.Page.QuerySelectorAll("input[name=scopes]"));
        Assert.False(initialCheckbox.HasAttribute("aria-invalid"));
        Assert.False(initialCheckbox.HasAttribute("aria-describedby"));

        browser.Clear("Orders");
        await browser.PressAsync("Allow");

        AssertHeadingAndTitle("Connect Living room TV?", browser);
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
        await AssertTokensAreRefusedAsync(device, code, "authorization_pending");
    }

    private static Client DeviceClient() => new()
    {
        ClientId = ClientId,
        ClientName = "Living room TV",
        AllowedGrantTypes = GrantTypes.DeviceFlow,
        RequireClientSecret = false,
        AllowOfflineAccess = true,
        AllowedScopes = { "openid", "email", "orders" }
    };

    private static void AssertHeadingAndTitle(string expected, Browser browser)
    {
        Assert.Equal(expected, browser.Page.QuerySelector("h1")?.TextContent);
        Assert.Equal(expected, browser.Title);
    }

    private static void AssertCodeWasNotAccepted(Browser browser)
    {
        AssertHeadingAndTitle("Connect a device", browser);
        var alert = browser.Page.QuerySelector("#auth-error[role=alert]");
        Assert.NotNull(alert);
        Assert.Contains("That code did not work", alert.TextContent);

        var input = browser.Page.QuerySelector("#user-code");
        Assert.NotNull(input);
        Assert.Equal("true", input.GetAttribute("aria-required"));
        Assert.Equal("true", input.GetAttribute("aria-invalid"));
        Assert.Equal("auth-error", input.GetAttribute("aria-describedby"));
    }

    private async Task<Browser> OpenSignedInBrowserAsync()
    {
        Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(Email);
        return browser;
    }

    private static async Task<DeviceCode> RequestCodeAsync(HttpClient device, string scope = "openid email offline_access")
    {
        (HttpStatusCode status, JsonElement body) = await PostAsync(device, "/connect/deviceauthorization",
            ("client_id", ClientId), ("scope", scope));
        Assert.Equal(HttpStatusCode.OK, status);
        return new DeviceCode(
            body.GetProperty("device_code").GetString()!,
            body.GetProperty("user_code").GetString()!,
            body.GetProperty("verification_uri").GetString()!,
            body.GetProperty("verification_uri_complete").GetString()!,
            body.GetProperty("expires_in").GetInt32());
    }

    private static Task<(HttpStatusCode Status, JsonElement Body)> RequestTokensAsync(HttpClient device, DeviceCode code) =>
        PostAsync(device, "/connect/token",
            ("grant_type", GrantType.DeviceFlow), ("client_id", ClientId), ("device_code", code.Secret));

    private static async Task AssertTokensAreRefusedAsync(HttpClient device, DeviceCode code, string expectedError)
    {
        (HttpStatusCode status, JsonElement body) = await RequestTokensAsync(device, code);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(expectedError, body.GetProperty("error").GetString());
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(
        HttpClient device, string path, params (string Name, string Value)[] values)
    {
        using var content = new FormUrlEncodedContent(values.Select(value => KeyValuePair.Create(value.Name, value.Value)));
        using HttpResponseMessage response = await device.PostAsync(path, content);
        Assert.True(
            response.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest, $"{path} returned {(int)response.StatusCode}.");
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, body.RootElement.Clone());
    }

    private sealed record DeviceCode(string Secret, string UserCode, string Link, string LinkWithCode, int ExpiresIn);
}

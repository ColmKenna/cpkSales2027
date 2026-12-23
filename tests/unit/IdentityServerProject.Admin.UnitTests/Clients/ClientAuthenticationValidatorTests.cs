using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Admin.UnitTests.Clients;

public class ClientAuthenticationValidatorTests
{
    [Fact]
    public void ValidateAndNormalize_ValidInputs_NormalizesTrimsAndDeduplicates()
    {
        var errors = new ValidationErrorDictionary();

        NormalizedClientAuthentication result = ClientAuthenticationValidator.ValidateAndNormalize(
            ClientAuthenticationValidationRequest.ForUpdate(
                [" authorization_code ", "authorization_code", "  ", "client_credentials"],
                new ClientEndpoints
                {
                    RedirectUris = [" https://example.com/cb ", "https://example.com/cb", ""],
                    PostLogoutRedirectUris = [" https://example.com/out ", "https://example.com/out", "   "],
                    AllowedCorsOrigins = [" https://EXAMPLE.com:443/ ", "https://example.com", "http://localhost:5173/"],
                    FrontChannelLogoutUri = " https://example.com/front ",
                    BackChannelLogoutUri = "   "
                }),
            errors);

        Assert.False(errors.HasErrors);
        Assert.Equal(["authorization_code", "client_credentials"], result.GrantTypes);
        Assert.Equal(["https://example.com/cb"], result.RedirectUris);
        Assert.Equal(["https://example.com/out"], result.PostLogoutRedirectUris);
        Assert.Equal(["https://example.com", "http://localhost:5173"], result.CorsOrigins);
        Assert.Equal("https://example.com/front", result.FrontChannelLogoutUri);
        Assert.Null(result.BackChannelLogoutUri);
    }

    [Fact]
    public void ValidateAndNormalize_EmptyGrantTypes_WhenOptional_ProducesNoErrors()
    {
        var errors = new ValidationErrorDictionary();

        NormalizedClientAuthentication result = ClientAuthenticationValidator.ValidateAndNormalize(
            ClientAuthenticationValidationRequest.ForCreate(
                grantTypes: ["  ", ""],
                redirectUris: null,
                postLogoutRedirectUris: null,
                corsOrigins: null),
            errors);

        Assert.False(errors.HasErrors);
        Assert.Empty(result.GrantTypes);
        Assert.Empty(result.RedirectUris);
        Assert.Empty(result.PostLogoutRedirectUris);
        Assert.Empty(result.CorsOrigins);
    }

    [Fact]
    public void ValidateAndNormalize_EmptyGrantTypes_WhenRequired_AddsPrefixedError()
    {
        var errors = new ValidationErrorDictionary();

        ClientAuthenticationValidator.ValidateAndNormalize(
            ClientAuthenticationValidationRequest.ForUpdate(
                ["   "],
                new ClientEndpoints()),
            errors);

        Assert.True(errors.HasErrors);
        Assert.Single(errors.Keys);
        Assert.True(errors.TryGetValue("GrantTypes", out string[]? messages));
        Assert.Equal(["At least one grant type must be selected."], messages);
    }

    [Fact]
    public void ValidateAndNormalize_UnprefixedInvalidFields_PopulatesCanonicalUnprefixedKeys()
    {
        var errors = new ValidationErrorDictionary();

        ClientAuthenticationValidator.ValidateAndNormalize(
            ClientAuthenticationValidationRequest.ForCreate(
                grantTypes: [new string('g', ValidationConstants.MaxGrantTypeLength + 1)],
                redirectUris: ["ftp://example.com/callback"],
                postLogoutRedirectUris: ["/relative/logout"],
                corsOrigins: ["https://example.com/with-path"]) with
            {
                FrontChannelLogoutUri = "not-a-uri",
                BackChannelLogoutUri = "not-a-uri"
            },
            errors);

        Assert.Equal(4, errors.Count);
        Assert.Contains("GrantTypes", errors.Keys);
        Assert.Contains("RedirectUris", errors.Keys);
        Assert.Contains("PostLogoutRedirectUris", errors.Keys);
        Assert.Contains("CorsOrigins", errors.Keys);
        Assert.DoesNotContain("FrontChannelLogoutUri", errors.Keys);
        Assert.DoesNotContain("BackChannelLogoutUri", errors.Keys);
    }

    [Fact]
    public void ValidateAndNormalize_PrefixedInvalidFieldsIncludingLogoutUris_PopulatesAllCanonicalKeys()
    {
        var errors = new ValidationErrorDictionary();

        ClientAuthenticationValidator.ValidateAndNormalize(
            ClientAuthenticationValidationRequest.ForUpdate(
                [new string('g', ValidationConstants.MaxGrantTypeLength + 1)],
                new ClientEndpoints
                {
                    RedirectUris = ["https://example.com/" + new string('r', ValidationConstants.MaxClientRedirectUriLength)],
                    PostLogoutRedirectUris = ["https://example.com/" + new string('p', ValidationConstants.MaxClientPostLogoutRedirectUriLength)],
                    AllowedCorsOrigins = ["https://example.com/" + new string('c', ValidationConstants.MaxClientCorsOriginLength)],
                    FrontChannelLogoutUri = "https://example.com/" + new string('f', ValidationConstants.MaxLogoutUriLength),
                    BackChannelLogoutUri = "javascript:alert(1)"
                }),
            errors);

        Assert.Equal(6, errors.Count);
        Assert.Equal(
            [$"Grant types cannot exceed {ValidationConstants.MaxGrantTypeLength} characters."],
            errors["GrantTypes"]);
        Assert.Equal(
            ["Each Redirect URI must be an absolute HTTP or HTTPS URL within the configured length limit."],
            errors["RedirectUris"]);
        Assert.Equal(
            ["Each Post-Logout Redirect URI must be an absolute HTTP or HTTPS URL within the configured length limit."],
            errors["PostLogoutRedirectUris"]);
        Assert.Equal(
            ["Each CORS Origin must contain only an HTTP or HTTPS scheme, host, and optional port."],
            errors["CorsOrigins"]);
        Assert.Equal(
            ["Front-channel logout URI must be an absolute HTTP or HTTPS URL within the configured length limit."],
            errors["FrontChannelLogoutUri"]);
        Assert.Equal(
            ["Back-channel logout URI must be an absolute HTTPS URL targeting an allowed public host within the configured length limit."],
            errors["BackChannelLogoutUri"]);
    }

    [Theory]
    [InlineData("http://client.example.com/logout")]
    [InlineData("https://127.0.0.1/logout")]
    [InlineData("https://localhost:7203/logout")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://10.0.0.1/logout")]
    [InlineData("https://[::ffff:127.0.0.1]/logout")]
    [InlineData("https://user:pass@client.example.com/logout")]
    public void ValidateAndNormalize_StrictPolicy_RejectsUnsafeBackChannelLogoutUris(string unsafeUri)
    {
        var errors = new ValidationErrorDictionary();

        ClientAuthenticationValidator.ValidateAndNormalize(
            ClientAuthenticationValidationRequest.ForUpdate(
                ["authorization_code"],
                new ClientEndpoints
                {
                    RedirectUris = ["https://client.example.com/callback"],
                    BackChannelLogoutUri = unsafeUri
                }),
            errors);

        Assert.True(errors.HasErrors);
        Assert.Contains("BackChannelLogoutUri", errors.Keys);
    }

    [Fact]
    public void ValidateAndNormalize_DevelopmentPolicy_AllowsLocalhostBackChannelLogoutUri()
    {
        var errors = new ValidationErrorDictionary();
        BackChannelLogoutPolicy devPolicy = BackChannelLogoutPolicy.Create(isDevelopmentOrTesting: true);

        NormalizedClientAuthentication result = ClientAuthenticationValidator.ValidateAndNormalize(
            ClientAuthenticationValidationRequest.ForUpdate(
                ["authorization_code"],
                new ClientEndpoints
                {
                    RedirectUris = ["https://localhost:7203/signin-oidc"],
                    BackChannelLogoutUri = " https://localhost:7203/backchannel-logout "
                },
                devPolicy),
            errors);

        Assert.False(errors.HasErrors);
        Assert.Equal("https://localhost:7203/backchannel-logout", result.BackChannelLogoutUri);
    }

    [Fact]
    public void ValidateAndNormalize_NullRequest_ThrowsArgumentNullException()
    {
        var errors = new ValidationErrorDictionary();

        Assert.Throws<ArgumentNullException>(() =>
            ClientAuthenticationValidator.ValidateAndNormalize(null!, errors));
    }

    [Fact]
    public void ValidateAndNormalize_NullErrorsDictionary_ThrowsArgumentNullException()
    {
        ClientAuthenticationValidationRequest request = ClientAuthenticationValidationRequest.ForCreate([], [], [], []);

        Assert.Throws<ArgumentNullException>(() =>
            ClientAuthenticationValidator.ValidateAndNormalize(request, null!));
    }

    [Fact]
    public void NormalizeCorsOrigins_PreservesTrimmedInvalidOriginsAndFlagsInvalid()
    {
        List<string> normalized = ClientAuthenticationValidator.NormalizeCorsOrigins(
            [" https://example.com:443/ ", "https://example.com", " invalid-origin ", "INVALID-ORIGIN"],
            out bool hasInvalidOrigin);

        Assert.True(hasInvalidOrigin);
        Assert.Equal(["https://example.com", "invalid-origin"], normalized);
    }
}

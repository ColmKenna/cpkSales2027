using Duende.IdentityModel.Client;
using Duende.IdentityModel.OidcClient;
using Duende.IdentityModel.OidcClient.Browser;
using Microsoft.Extensions.Logging;

namespace Sales.Tablet.Core.Day;

public enum SignInStatus
{
    Done,
    NoConnection,

    /// <summary>The rep closed the sign-in page.</summary>
    Cancelled,

    /// <summary>The rep has to sign in themselves, because the app can't act for them any more.</summary>
    SignInAgain,
    Failed
}

/// <param name="Session">Null unless it worked.</param>
public sealed record SignInResult(SignInStatus Status, TabletSession? Session = null);

/// <summary>Signs reps in with the identity server's own page, in the device's browser.</summary>
public sealed class SignInClient(
    HttpClient http,
    HttpMessageHandler handler,
    IBrowser browser,
    TabletSettings settings,
    TimeProvider timeProvider,
    ILogger<SignInClient> logger)
{
    private static readonly TimeSpan ReachTimeout = TimeSpan.FromSeconds(10);

    private readonly OidcClient _client = new(new OidcClientOptions
    {
        Authority = settings.IdentityServer.AbsoluteUri.TrimEnd('/'),
        ClientId = TabletSettings.ClientId,
        RedirectUri = TabletSettings.RedirectUri,
        Scope = "openid profile roles api offline_access",
        Browser = browser,
        HttpClientFactory = _ => new HttpClient(handler, disposeHandler: false)
    });

    public async Task<SignInResult> SignInAsync(CancellationToken cancellationToken = default)
    {
        if (!await IsReachableAsync(cancellationToken))
            return new SignInResult(SignInStatus.NoConnection);

        // The browser may still know whoever used the tablet last.
        var request = new LoginRequest { FrontChannelExtraParameters = new Parameters { { "prompt", "login" } } };
        LoginResult result = await _client.LoginAsync(request, cancellationToken);
        if (result.Error == nameof(BrowserResultType.UserCancel))
            return new SignInResult(SignInStatus.Cancelled);
        if (result.IsError || result.User.FindFirst("sub")?.Value is not { } repId || result.RefreshToken is null)
        {
            logger.LogWarning("Signing in failed: {Error} {Description}", result.Error, result.ErrorDescription);
            return new SignInResult(SignInStatus.Failed);
        }

        return new SignInResult(SignInStatus.Done, new TabletSession(
            repId,
            result.User.FindFirst("name")?.Value ?? "Signed in",
            timeProvider.GetUtcNow(),
            result.AccessToken,
            timeProvider.GetUtcNow().AddSeconds(result.TokenResponse.ExpiresIn),
            result.RefreshToken));
    }

    /// <summary>Returns the session as it is while its access token still works, and otherwise with another one.</summary>
    public async Task<SignInResult> RenewAsync(TabletSession session, CancellationToken cancellationToken = default)
    {
        // A minute is for a slow connection.
        if (session.AccessTokenExpiresAt > timeProvider.GetUtcNow().AddMinutes(1))
            return new SignInResult(SignInStatus.Done, session);
        if (!await IsReachableAsync(cancellationToken))
            return new SignInResult(SignInStatus.NoConnection);

        var result = await _client.RefreshTokenAsync(session.RefreshToken, cancellationToken: cancellationToken);
        if (!result.IsError)
            return new SignInResult(SignInStatus.Done, session with
            {
                AccessToken = result.AccessToken,
                AccessTokenExpiresAt = timeProvider.GetUtcNow().AddSeconds(result.ExpiresIn),
                RefreshToken = result.RefreshToken
            });

        logger.LogWarning("Renewing the session failed: {Error} {Description}", result.Error, result.ErrorDescription);
        return new SignInResult(result.Error == "invalid_grant" ? SignInStatus.SignInAgain : SignInStatus.Failed);
    }

    /// <summary>
    ///     Tells the identity server that nobody may renew a session any more. When it can't be reached, that ends by itself
    ///     24 hours after the rep signed in.
    /// </summary>
    public async Task RevokeAsync(TabletSession session)
    {
        using var timeout = new CancellationTokenSource(ReachTimeout);
        using var request = new TokenRevocationRequest
        {
            Address = new Uri(settings.IdentityServer, "connect/revocation").AbsoluteUri,
            ClientId = TabletSettings.ClientId,
            ClientCredentialStyle = ClientCredentialStyle.PostBody,
            Token = session.RefreshToken,
            TokenTypeHint = "refresh_token"
        };
        try
        {
            TokenRevocationResponse response = await http.RevokeTokenAsync(request, timeout.Token);
            if (response.IsError)
                logger.LogWarning("Ending the session on the server failed: {Error}", response.Error);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Ending the session on the server took too long.");
        }
    }

    // The library reports a missing connection like any other error, so this asks first.
    private async Task<bool> IsReachableAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ReachTimeout);
        try
        {
            using HttpResponseMessage response = await http.GetAsync(
                new Uri(settings.IdentityServer, ".well-known/openid-configuration"), timeout.Token);
            return true;
        }
        catch (Exception exception) when (NoConnection.Is(exception, cancellationToken))
        {
            return false;
        }
    }
}

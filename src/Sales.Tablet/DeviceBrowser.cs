using Duende.IdentityModel.OidcClient.Browser;
using IBrowser = Duende.IdentityModel.OidcClient.Browser.IBrowser;

namespace Sales.Tablet;

/// <summary>Opens the sign-in page in the device's browser, so that the app never sees the password.</summary>
internal sealed class DeviceBrowser : IBrowser
{
    public async Task<BrowserResult> InvokeAsync(BrowserOptions options, CancellationToken cancellationToken = default)
    {
        try
        {
            WebAuthenticatorResult result = await MainThread.InvokeOnMainThreadAsync(() =>
                WebAuthenticator.Default.AuthenticateAsync(new Uri(options.StartUrl), new Uri(options.EndUrl)));
            string query = string.Join('&', result.Properties.Select(
                property => $"{Uri.EscapeDataString(property.Key)}={Uri.EscapeDataString(property.Value)}"));
            return new BrowserResult { ResultType = BrowserResultType.Success, Response = $"{options.EndUrl}?{query}" };
        }
        catch (OperationCanceledException)
        {
            return new BrowserResult
            {
                ResultType = BrowserResultType.UserCancel, Error = nameof(BrowserResultType.UserCancel)
            };
        }
    }
}

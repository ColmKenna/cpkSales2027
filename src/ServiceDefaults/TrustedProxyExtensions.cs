using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;

namespace Microsoft.Extensions.Hosting;

public static class TrustedProxyExtensions
{
    private const string ProxiesKey = "ForwardedHeaders:KnownProxies";
    private const string NetworksKey = "ForwardedHeaders:KnownNetworks";

    /// <summary>
    ///     Believes the proxies listed under <c>ForwardedHeaders:KnownProxies</c> and
    ///     <c>ForwardedHeaders:KnownNetworks</c> about a visitor's address and whether they used HTTPS. Nobody else is
    ///     believed, so a visitor can't make up an address to get around a limit.
    /// </summary>
    /// <remarks>
    ///     Without a list this changes nothing, so that the host's own switch, ASPNETCORE_FORWARDEDHEADERS_ENABLED, keeps
    ///     working.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A listed proxy or network is not an address.</exception>
    public static WebApplication UseTrustedProxies(this WebApplication app)
    {
        string[] proxies = app.Configuration.GetSection(ProxiesKey).Get<string[]>() ?? [];
        string[] networks = app.Configuration.GetSection(NetworksKey).Get<string[]>() ?? [];
        if (proxies.Length == 0 && networks.Length == 0)
            return app;

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
        };
        // The defaults believe anything on the same computer.
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (string proxy in proxies)
            options.KnownProxies.Add(
                IPAddress.TryParse(proxy, out IPAddress? address) ? address : throw NotAnAddress(ProxiesKey, proxy));
        foreach (string network in networks)
            options.KnownIPNetworks.Add(
                System.Net.IPNetwork.TryParse(network, out System.Net.IPNetwork parsed)
                    ? parsed
                    : throw NotAnAddress(NetworksKey, network));

        app.UseForwardedHeaders(options);
        return app;
    }

    private static InvalidOperationException NotAnAddress(string key, string value) =>
        new($"{key} has '{value}', which is not an IP address{(key == NetworksKey ? " range such as 10.0.0.0/8" : null)}.");
}

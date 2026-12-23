using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;

namespace IdentityServerProject.Services.Validation;

public static class UriValidationHelper
{
    /// <summary>What an address is, as far as sending a logout notification to it is concerned.</summary>
    private enum AddressKind
    {
        /// <summary>Refused even when an administrator allows the host.</summary>
        Blocked,

        /// <summary>Allowed when the policy allows loopback, or the host is on the allowlist.</summary>
        Loopback,

        /// <summary>Allowed only when the host is on the allowlist.</summary>
        Private,

        Public
    }

    /// <summary>The first match decides. An address that matches nothing is public.</summary>
    private static readonly (IPNetwork Network, AddressKind Kind)[] IPv4Ranges =
    [
        (IPNetwork.Parse("0.0.0.0/8"), AddressKind.Blocked),      // Unspecified, "this network"
        (IPNetwork.Parse("169.254.0.0/16"), AddressKind.Blocked), // Link-local, including cloud metadata 169.254.169.254
        (IPNetwork.Parse("192.0.0.0/24"), AddressKind.Blocked),   // IETF protocol assignments
        (IPNetwork.Parse("224.0.0.0/4"), AddressKind.Blocked),    // Multicast
        (IPNetwork.Parse("240.0.0.0/4"), AddressKind.Blocked),    // Reserved, broadcast
        (IPNetwork.Parse("10.0.0.0/8"), AddressKind.Private),     // RFC 1918
        (IPNetwork.Parse("172.16.0.0/12"), AddressKind.Private),  // RFC 1918
        (IPNetwork.Parse("192.168.0.0/16"), AddressKind.Private), // RFC 1918
        (IPNetwork.Parse("100.64.0.0/10"), AddressKind.Private),  // Carrier-grade NAT, RFC 6598
        (IPNetwork.Parse("198.18.0.0/15"), AddressKind.Private)   // Network benchmarking
    ];

    /// <inheritdoc cref="IPv4Ranges" />
    private static readonly (IPNetwork Network, AddressKind Kind)[] IPv6Ranges =
    [
        (IPNetwork.Parse("::/128"), AddressKind.Blocked),     // Unspecified
        (IPNetwork.Parse("fe80::/10"), AddressKind.Blocked),  // Link-local
        (IPNetwork.Parse("ff00::/8"), AddressKind.Blocked),   // Multicast
        (IPNetwork.Parse("2001::/32"), AddressKind.Blocked),  // Teredo
        (IPNetwork.Parse("fec0::/10"), AddressKind.Private),  // Site-local, deprecated
        (IPNetwork.Parse("fc00::/7"), AddressKind.Private)    // Unique local
    ];

    /// <summary>IPv6 ranges whose addresses carry an IPv4 address, which then decides.</summary>
    private static readonly (IPNetwork Network, int IPv4Offset)[] IPv4CarrierRanges =
    [
        (IPNetwork.Parse("::/96"), 12),        // IPv4-compatible, deprecated
        (IPNetwork.Parse("64:ff9b::/96"), 12), // NAT64
        (IPNetwork.Parse("2002::/16"), 2)      // 6to4
    ];

    public static bool IsValidHttpOrHttpsUri(string? uri, int maxLength) =>
        TryParseHttpOrHttpsUri(uri, maxLength, out _);

    public static bool IsValidBackChannelLogoutUri(
        string? uri,
        int maxLength,
        BackChannelLogoutPolicy? policy = null)
    {
        BackChannelLogoutPolicy effectivePolicy = policy ?? BackChannelLogoutPolicy.Strict;

        if (!TryParseHttpOrHttpsUri(uri, maxLength, out Uri? parsed))
            return false;

        if (effectivePolicy.RequireHttps && parsed.Scheme != Uri.UriSchemeHttps)
            return false;

        if (HasUserInfo(parsed))
            return false;

        string host = BackChannelLogoutPolicy.NormalizeHost(parsed.DnsSafeHost);
        if (host.Length == 0)
            return false;

        if (IsLocalhostHost(host))
            return effectivePolicy.AllowLoopback || effectivePolicy.IsHostAllowed(host);

        // A name is checked again when it is resolved, before anything is sent to it.
        return !IPAddress.TryParse(host, out IPAddress? address) ||
               IsAllowedBackChannelLogoutIpAddress(address, effectivePolicy, host);
    }

    public static bool IsLocalhostHost(string? host)
    {
        string normalized = BackChannelLogoutPolicy.NormalizeHost(host);
        return string.Equals(normalized, "localhost", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAllowedBackChannelLogoutIpAddress(
        IPAddress address,
        BackChannelLogoutPolicy? policy = null,
        string? host = null)
    {
        ArgumentNullException.ThrowIfNull(address);

        BackChannelLogoutPolicy effectivePolicy = policy ?? BackChannelLogoutPolicy.Strict;
        bool isAllowlistedHost = effectivePolicy.IsHostAllowed(host) ||
                                 effectivePolicy.IsHostAllowed(address.ToString());

        return Classify(address) switch
        {
            AddressKind.Public => true,
            AddressKind.Private => isAllowlistedHost,
            AddressKind.Loopback => effectivePolicy.AllowLoopback || isAllowlistedHost,
            _ => false
        };
    }

    private static AddressKind Classify(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        // Not true for "::1%3". That falls through to the ranges below, which block it.
        if (IPAddress.IsLoopback(address))
            return AddressKind.Loopback;

        bool isIPv6 = address.AddressFamily == AddressFamily.InterNetworkV6;
        foreach ((IPNetwork network, AddressKind kind) in isIPv6 ? IPv6Ranges : IPv4Ranges)
            if (network.Contains(address))
                return kind;

        if (isIPv6)
            foreach ((IPNetwork network, int offset) in IPv4CarrierRanges)
                if (network.Contains(address))
                    return Classify(new IPAddress(address.GetAddressBytes().AsSpan(offset, 4)));

        return AddressKind.Public;
    }

    private static bool TryParseHttpOrHttpsUri(string? uri, int maxLength, [NotNullWhen(true)] out Uri? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(uri))
            return false;

        string trimmed = uri.Trim();
        return trimmed.Length <= maxLength &&
               Uri.TryCreate(trimmed, UriKind.Absolute, out parsed) &&
               (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps);
    }

    /// <summary>Also finds an empty user name, such as <c>https://@host</c>, which the parsed value hides.</summary>
    private static bool HasUserInfo(Uri uri)
    {
        if (uri.UserInfo.Length > 0)
            return true;

        string original = uri.OriginalString;
        int schemeSeparator = original.IndexOf("://", StringComparison.Ordinal);
        if (schemeSeparator < 0)
            return false;

        ReadOnlySpan<char> authority = original.AsSpan(schemeSeparator + 3);
        int authorityEnd = authority.IndexOfAny('/', '?', '#');
        return (authorityEnd < 0 ? authority : authority[..authorityEnd]).Contains('@');
    }

    public static bool TryNormalizeCorsOrigin(string? origin, int maxLength, out string normalizedOrigin)
    {
        normalizedOrigin = string.Empty;
        if (!TryParseHttpOrHttpsUri(origin, maxLength, out Uri? parsed))
            return false;

        if (!string.IsNullOrEmpty(parsed.UserInfo)
            || parsed.AbsolutePath != "/"
            || !string.IsNullOrEmpty(parsed.Query)
            || !string.IsNullOrEmpty(parsed.Fragment))
            return false;

        normalizedOrigin = parsed.GetLeftPart(UriPartial.Authority);
        return normalizedOrigin.Length <= maxLength;
    }
}

namespace IdentityServerProject.Configuration;

/// <summary>
///     Explicit cache expiration settings for Duende IdentityServer's configuration store cache
///     (clients, resources/scopes, and CORS origins) and the host-owned security stamp and
///     current-roles caches.
///     Duende store defaults match Duende's 15-minute
///     <see cref="Duende.IdentityServer.Configuration.CachingOptions" /> values, stated explicitly
///     in configuration rather than left implicit in the SDK.
/// </summary>
public sealed class IdentityServerCachingOptions
{
    public const string SectionName = "IdentityServer:Caching";

    public const int DefaultClientStoreExpirationSeconds = 900;
    public const int DefaultResourceStoreExpirationSeconds = 900;
    public const int DefaultCorsExpirationSeconds = 900;
    public const int DefaultSecurityStampExpirationSeconds = 60;
    public const int DefaultCurrentRolesExpirationSeconds = 60;

    public int ClientStoreExpirationSeconds { get; set; } = DefaultClientStoreExpirationSeconds;
    public int ResourceStoreExpirationSeconds { get; set; } = DefaultResourceStoreExpirationSeconds;
    public int CorsExpirationSeconds { get; set; } = DefaultCorsExpirationSeconds;
    public int SecurityStampExpirationSeconds { get; set; } = DefaultSecurityStampExpirationSeconds;
    public int CurrentRolesExpirationSeconds { get; set; } = DefaultCurrentRolesExpirationSeconds;

    public bool IsValid =>
        ClientStoreExpirationSeconds > 0 &&
        ResourceStoreExpirationSeconds > 0 &&
        CorsExpirationSeconds > 0 &&
        SecurityStampExpirationSeconds > 0 &&
        CurrentRolesExpirationSeconds > 0;
}

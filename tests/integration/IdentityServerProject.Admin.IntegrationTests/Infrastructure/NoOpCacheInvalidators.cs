using IdentityServerProject.Security;
using IdentityServerProject.Services.Caching;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

/// <summary>For tests that build a service by hand and do not look at its caching.</summary>
internal sealed class NoOpConfigurationStoreCacheInvalidator : IConfigurationStoreCacheInvalidator
{
    public Task InvalidateClientAsync(string clientId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task InvalidateCorsOriginsAsync(IEnumerable<string> origins, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task InvalidateResourcesAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

/// <inheritdoc cref="NoOpConfigurationStoreCacheInvalidator" />
internal sealed class NoOpSecurityStampCacheInvalidator : ISecurityStampCacheInvalidator
{
    public Task InvalidateUserAsync(string userId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

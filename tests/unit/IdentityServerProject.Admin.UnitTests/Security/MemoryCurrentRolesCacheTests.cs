using IdentityServerProject.Configuration;
using IdentityServerProject.Security;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace IdentityServerProject.Admin.UnitTests.Security;

public sealed class MemoryCurrentRolesCacheTests : IDisposable
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly MemoryCache _memoryCache = new(new MemoryCacheOptions());
    private readonly MemoryCurrentRolesCache _cache;

    public MemoryCurrentRolesCacheTests()
    {
        _cache = new MemoryCurrentRolesCache(
            _memoryCache,
            Options.Create(new IdentityServerCachingOptions { CurrentRolesExpirationSeconds = 60 }),
            _clock);
    }

    public void Dispose() => _memoryCache.Dispose();

    [Fact]
    public async Task Should_ReturnCachedSnapshotWithinTtlAndRefetchAfterExpiry()
    {
        int calls = 0;
        Task<CurrentRolesSnapshot?> Fetch(CancellationToken _)
        {
            calls++;
            return Task.FromResult<CurrentRolesSnapshot?>(
                new CurrentRolesSnapshot("user-1", "User One", "user1@example.com", true, null, [$"Role-{calls}"]));
        }

        CurrentRolesSnapshot? first = await _cache.GetOrFetchAsync("user-1", Fetch);
        _clock.Advance(TimeSpan.FromSeconds(59));
        CurrentRolesSnapshot? second = await _cache.GetOrFetchAsync("user-1", Fetch);

        Assert.Equal(1, calls);
        Assert.Equal("Role-1", Assert.Single(first!.Roles));
        Assert.Equal("Role-1", Assert.Single(second!.Roles));

        _clock.Advance(TimeSpan.FromSeconds(2));
        CurrentRolesSnapshot? third = await _cache.GetOrFetchAsync("user-1", Fetch);

        Assert.Equal(2, calls);
        Assert.Equal("Role-2", Assert.Single(third!.Roles));
    }

    [Fact]
    public async Task Should_NeverCacheNullSnapshots()
    {
        int calls = 0;
        Task<CurrentRolesSnapshot?> Fetch(CancellationToken _)
        {
            calls++;
            return Task.FromResult<CurrentRolesSnapshot?>(null);
        }

        Assert.Null(await _cache.GetOrFetchAsync("missing-user", Fetch));
        Assert.Null(await _cache.GetOrFetchAsync("missing-user", Fetch));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Should_EvictOnlyTargetUser_When_InvalidateUserIsCalled()
    {
        int user1Calls = 0;
        int user2Calls = 0;

        await _cache.GetOrFetchAsync("user-1", _ =>
        {
            user1Calls++;
            return Task.FromResult<CurrentRolesSnapshot?>(
                new CurrentRolesSnapshot("user-1", "User One", "user1@example.com", true, null, ["Rep"]));
        });
        await _cache.GetOrFetchAsync("user-2", _ =>
        {
            user2Calls++;
            return Task.FromResult<CurrentRolesSnapshot?>(
                new CurrentRolesSnapshot("user-2", "User Two", "user2@example.com", true, null, ["Manager"]));
        });

        _cache.InvalidateUser("user-1");

        await _cache.GetOrFetchAsync("user-1", _ =>
        {
            user1Calls++;
            return Task.FromResult<CurrentRolesSnapshot?>(
                new CurrentRolesSnapshot("user-1", "User One", "user1@example.com", true, null, []));
        });
        await _cache.GetOrFetchAsync("user-2", _ =>
        {
            user2Calls++;
            return Task.FromResult<CurrentRolesSnapshot?>(
                new CurrentRolesSnapshot("user-2", "User Two", "user2@example.com", true, null, []));
        });

        Assert.Equal(2, user1Calls);
        Assert.Equal(1, user2Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_KeepNewerEntry_When_AnOlderFetchCompletesAfterInvalidation(bool userExisted)
    {
        var pending = new TaskCompletionSource<CurrentRolesSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ValueTask<CurrentRolesSnapshot?> oldRead = _cache.GetOrFetchAsync("user-1", _ => pending.Task);
        _cache.InvalidateUser("user-1");
        var current = new CurrentRolesSnapshot("user-1", "User", null, true, null, []);
        await _cache.GetOrFetchAsync("user-1", _ => Task.FromResult<CurrentRolesSnapshot?>(current));

        pending.SetResult(userExisted ? current with { Roles = ["Manager"] } : null);
        await oldRead;

        Assert.Same(current, await _cache.GetOrFetchAsync("user-1", _ => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task Should_EvictAllUsersAndNotCacheInFlightStaleFetch_When_InvalidateAllIsCalled()
    {
        int user1Calls = 0;
        int user2Calls = 0;

        await _cache.GetOrFetchAsync("user-1", _ =>
        {
            user1Calls++;
            return Task.FromResult<CurrentRolesSnapshot?>(
                new CurrentRolesSnapshot("user-1", "User One", "user1@example.com", true, null, ["OldRole"]));
        });

        // Start a fetch for user-2 during which InvalidateAll runs before the fetch completes.
        await _cache.GetOrFetchAsync("user-2", _ =>
        {
            user2Calls++;
            _cache.InvalidateAll();
            return Task.FromResult<CurrentRolesSnapshot?>(
                new CurrentRolesSnapshot("user-2", "User Two", "user2@example.com", true, null, ["StaleRole"]));
        });

        // Both user-1 (previously cached) and user-2 (in-flight during epoch bump) must miss.
        CurrentRolesSnapshot? refreshed1 = await _cache.GetOrFetchAsync("user-1", _ =>
        {
            user1Calls++;
            return Task.FromResult<CurrentRolesSnapshot?>(
                new CurrentRolesSnapshot("user-1", "User One", "user1@example.com", true, null, []));
        });
        CurrentRolesSnapshot? refreshed2 = await _cache.GetOrFetchAsync("user-2", _ =>
        {
            user2Calls++;
            return Task.FromResult<CurrentRolesSnapshot?>(
                new CurrentRolesSnapshot("user-2", "User Two", "user2@example.com", true, null, []));
        });

        Assert.Equal(2, user1Calls);
        Assert.Equal(2, user2Calls);
        Assert.Empty(refreshed1!.Roles);
        Assert.Empty(refreshed2!.Roles);
    }
}

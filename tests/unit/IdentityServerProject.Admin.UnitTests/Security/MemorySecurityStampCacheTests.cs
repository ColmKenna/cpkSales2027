using IdentityServerProject.Configuration;
using IdentityServerProject.Security;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace IdentityServerProject.Admin.UnitTests.Security;

public sealed class MemorySecurityStampCacheTests : IDisposable
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly MemoryCache _memoryCache = new(new MemoryCacheOptions());
    private readonly MemorySecurityStampCache _cache;

    public MemorySecurityStampCacheTests()
    {
        _cache = new MemorySecurityStampCache(
            _memoryCache,
            Options.Create(new IdentityServerCachingOptions { SecurityStampExpirationSeconds = 60 }),
            _clock);
    }

    public void Dispose() => _memoryCache.Dispose();

    [Fact]
    public async Task Should_ReturnCachedStampWithinTtlAndRefetchAfterExpiry()
    {
        int calls = 0;
        Task<string?> Fetch(CancellationToken _)
        {
            calls++;
            return Task.FromResult<string?>($"stamp-{calls}");
        }

        string? first = await _cache.GetOrFetchAsync("user-1", Fetch);
        _clock.Advance(TimeSpan.FromSeconds(59));
        string? second = await _cache.GetOrFetchAsync("user-1", Fetch);

        Assert.Equal(1, calls);
        Assert.Equal("stamp-1", first);
        Assert.Equal("stamp-1", second);

        _clock.Advance(TimeSpan.FromSeconds(2));
        string? third = await _cache.GetOrFetchAsync("user-1", Fetch);

        Assert.Equal(2, calls);
        Assert.Equal("stamp-2", third);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Should_NeverCacheNullOrEmptyStamps(string? stamp)
    {
        int calls = 0;
        Task<string?> Fetch(CancellationToken _)
        {
            calls++;
            return Task.FromResult(stamp);
        }

        Assert.Equal(stamp, await _cache.GetOrFetchAsync("missing-user", Fetch));
        Assert.Equal(stamp, await _cache.GetOrFetchAsync("missing-user", Fetch));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Should_EvictOnlyTargetUser_When_InvalidateUserAsyncIsCalled()
    {
        int user1Calls = 0;
        int user2Calls = 0;

        await _cache.GetOrFetchAsync("user-1", _ =>
        {
            user1Calls++;
            return Task.FromResult<string?>("stamp-user-1");
        });
        await _cache.GetOrFetchAsync("user-2", _ =>
        {
            user2Calls++;
            return Task.FromResult<string?>("stamp-user-2");
        });

        await _cache.InvalidateUserAsync("user-1");

        string? user1Refreshed = await _cache.GetOrFetchAsync("user-1", _ =>
        {
            user1Calls++;
            return Task.FromResult<string?>("stamp-user-1-new");
        });
        string? user2Cached = await _cache.GetOrFetchAsync("user-2", _ =>
        {
            user2Calls++;
            return Task.FromResult<string?>("stamp-user-2-new");
        });

        Assert.Equal(2, user1Calls);
        Assert.Equal(1, user2Calls);
        Assert.Equal("stamp-user-1-new", user1Refreshed);
        Assert.Equal("stamp-user-2", user2Cached);
    }

    [Theory]
    [InlineData("stamp-revoked")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Should_KeepNewerEntry_When_AnOlderFetchCompletesAfterInvalidation(string? staleStamp)
    {
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ValueTask<string?> oldRead = _cache.GetOrFetchAsync("user-1", _ => pending.Task);
        await _cache.InvalidateUserAsync("user-1");
        await _cache.GetOrFetchAsync("user-1", _ => Task.FromResult<string?>("stamp-current"));

        pending.SetResult(staleStamp);
        Assert.Equal(staleStamp, await oldRead);

        Assert.Equal("stamp-current", await _cache.GetOrFetchAsync("user-1", _ => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task Should_NotRecacheRevokedStamp_When_AnOlderFetchCompletesAfterInvalidation()
    {
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ValueTask<string?> oldRead = _cache.GetOrFetchAsync("user-1", _ => pending.Task);

        await _cache.InvalidateUserAsync("user-1");

        pending.SetResult("stamp-revoked");
        Assert.Equal("stamp-revoked", await oldRead);

        int subsequentCalls = 0;
        string? fresh = await _cache.GetOrFetchAsync("user-1", _ =>
        {
            subsequentCalls++;
            return Task.FromResult<string?>("stamp-fresh");
        });

        Assert.Equal(1, subsequentCalls);
        Assert.Equal("stamp-fresh", fresh);
    }
}

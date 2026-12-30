using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Sales.Api.Data;

namespace Sales.Api.Features.Tablet;

internal sealed class SnapshotEntry(RepSnapshot row, SnapshotFacts? facts)
{
    private readonly HashSet<int> _locations = [.. row.LocationIds];

    public string RepId { get; } = row.RepId;
    public DateTimeOffset TakenAtUtc { get; } = row.TakenAtUtc;
    public SnapshotFacts? Facts { get; } = facts;
    public bool ContainsLocation(int id) => _locations.Contains(id);

    public long EstimateBytes() =>
        512L + 2L * RepId.Length + 32L * _locations.Count + (Facts?.EstimateBytes() ?? 0);
}

/// <summary>One bounded cache per API instance. Only the request doing the load uses its own database context.</summary>
internal sealed class SnapshotReader : IDisposable
{
    private readonly IMemoryCache _cache;
    private readonly Func<byte[], SnapshotFacts> _unpack;
    // A fixed number of gates also bounds coordination memory for arbitrary invalid snapshot IDs.
    private readonly SemaphoreSlim[] _gates = [.. Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1))];

    public SnapshotReader() : this(128L * 1024 * 1024, SnapshotFacts.Unpack) { }

    internal SnapshotReader(long sizeLimit, Func<byte[], SnapshotFacts> unpack)
    {
        _cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = sizeLimit });
        _unpack = unpack;
    }

    public async Task<SnapshotEntry?> ReadAsync(
        OrderingDbContext db, Guid id, string repId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_cache.TryGetValue(id, out SnapshotEntry? hit))
            return hit?.RepId == repId ? hit : null;

        SemaphoreSlim gate = _gates[(uint)id.GetHashCode() % _gates.Length];
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_cache.TryGetValue(id, out hit))
                return hit?.RepId == repId ? hit : null;

            SnapshotEntry? entry = await LoadAsync(db, id, repId, cancellationToken, _unpack);
            if (entry is null)
                return null;

            return _cache.Set(id, entry, new MemoryCacheEntryOptions
            {
                Size = entry.EstimateBytes(),
                SlidingExpiration = TimeSpan.FromMinutes(10),
                AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1)
            });
        }
        finally
        {
            gate.Release();
        }
    }

    internal static async Task<SnapshotEntry?> LoadAsync(
        OrderingDbContext db, Guid id, string repId, CancellationToken cancellationToken,
        Func<byte[], SnapshotFacts> unpack)
    {
        RepSnapshot? row = await db.RepSnapshots.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == id && s.RepId == repId, cancellationToken);
        if (row is null || row.RepId != repId)
            return null;
        return new SnapshotEntry(row, row.Prices is null ? null : unpack(row.Prices));
    }

    public void Dispose()
    {
        _cache.Dispose();
        foreach (SemaphoreSlim gate in _gates)
            gate.Dispose();
    }
}

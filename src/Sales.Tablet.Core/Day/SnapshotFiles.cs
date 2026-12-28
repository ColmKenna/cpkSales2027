using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sales.Tablet.Core.Day;

/// <summary>
///     Keeps the latest snapshot of each rep who used the tablet. A new one replaces the whole file and nothing else, so
///     what a rep records must never be saved here.
/// </summary>
public sealed class SnapshotFiles(TabletSettings settings)
{
    // Goes up when the app can't read what an earlier version saved. The rep then downloads their day again.
    private const int Format = 1;

    private string Folder => Path.Combine(settings.Folder, "snapshots");

    /// <summary>Returns null when the rep has none here, or it can't be read.</summary>
    public async Task<RepSnapshot?> ReadAsync(string repId, CancellationToken cancellationToken = default)
    {
        try
        {
            return Parse(await File.ReadAllBytesAsync(PathOf(repId), cancellationToken), repId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Reads a snapshot, or returns null when it is damaged or another rep's.</summary>
    public static RepSnapshot? Parse(byte[] content, string repId)
    {
        try
        {
            RepSnapshot? snapshot = JsonSerializer.Deserialize(content, TabletJson.Default.RepSnapshot);
            return snapshot?.RepId == repId ? snapshot : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Replaces the rep's snapshot. If the tablet stops halfway, the earlier one is still there.</summary>
    public async Task SaveAsync(string repId, byte[] content, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Folder);
        string path = PathOf(repId), unfinished = path + ".new";
        await using (var file = new FileStream(unfinished, FileMode.Create, FileAccess.Write))
        {
            await file.WriteAsync(content, cancellationToken);
            file.Flush(flushToDisk: true);
        }

        File.Move(unfinished, path, overwrite: true);
    }

    private string PathOf(string repId) =>
        Path.Combine(Folder, $"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(repId)))}.{Format}.json");
}

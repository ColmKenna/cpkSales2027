using System.Text.Json;

namespace Sales.Tablet.Core.Day;

/// <summary>
///     Keeps the latest snapshot of each rep who used the tablet. A new one replaces the whole file and nothing else, so
///     what a rep records must never be saved here.
/// </summary>
public sealed class SnapshotFiles(TabletSettings settings)
{
    // Goes up when the app can't read what an earlier version saved. The rep then downloads their day again.
    private const int Format = 8;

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
        // Flushing a whole day to the disk blocks its thread, which must not be the one that draws the page.
        await Task.Run(() => DeviceFile.WriteAsync(PathOf(repId), content, cancellationToken), cancellationToken);
        for (int earlier = 1; earlier < Format; earlier++)
            File.Delete(PathOf(repId, earlier));
    }

    /// <summary>Deletes what the rep downloaded, which has nothing that they recorded.</summary>
    public void Delete(string repId)
    {
        try
        {
            for (int format = 1; format <= Format; format++)
                File.Delete(PathOf(repId, format));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The rep never downloaded any, or it stays out of reach until they sign in again.
        }
    }

    private string PathOf(string repId, int format = Format) =>
        Path.Combine(Folder, $"{DeviceFile.NameFor(repId)}.{format}.json");
}

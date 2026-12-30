using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Work;

/// <summary>
///     Keeps each Call, or anything else that a rep records here, in a file of its own, apart from the snapshots and from other
///     reps' work. Nothing but the rep, or the server having it for a week, ever deletes one.
/// </summary>
/// <param name="name">The folder that they are in.</param>
public sealed class WorkFiles<T>(TabletSettings settings, string name, JsonTypeInfo<T> json) where T : CapturedWork
{
    /// <summary>Reads everything of a rep. Unreadable is how many files are damaged. They stay where they are.</summary>
    public async Task<(List<T> Items, int Unreadable)> ReadAsync(string repId)
    {
        List<T> items = [];
        int unreadable = 0;
        string folder = FolderOf(repId);
        foreach (string path in Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : [])
        {
            try
            {
                T? item = JsonSerializer.Deserialize(await File.ReadAllBytesAsync(path), json);
                if (item?.RepId == repId)
                    items.Add(item);
                else
                    unreadable++;
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
            {
                unreadable++;
            }
        }

        return (items, unreadable);
    }

    /// <summary>Counts what every rep who used the tablet did not send. Damaged files don't count.</summary>
    public async Task<int> CountUnsentAsync()
    {
        int unsent = 0;
        string root = Path.Combine(settings.Folder, name);
        foreach (string path in Directory.Exists(root)
                     ? Directory.GetFiles(root, "*.json", SearchOption.AllDirectories)
                     : [])
        {
            try
            {
                if (JsonSerializer.Deserialize(await File.ReadAllBytesAsync(path), json)?.IsUnsent == true)
                    unsent++;
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
            {
                // Its own rep is told about it.
            }
        }

        return unsent;
    }

    // Flushing to the disk blocks its thread, which must not be the one that draws the page or that other files wait for.
    public Task WriteAsync(T item, byte[] content) => Task.Run(() => DeviceFile.WriteAsync(PathOf(item), content));

    public void Delete(T item) => File.Delete(PathOf(item));

    internal byte[] Serialize(T item) => JsonSerializer.SerializeToUtf8Bytes(item, json);

    private string FolderOf(string repId) => Path.Combine(settings.Folder, name, DeviceFile.NameFor(repId));

    private string PathOf(T item) => Path.Combine(FolderOf(item.RepId), $"{item.Id:N}.json");
}

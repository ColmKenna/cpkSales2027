using System.Text.Json;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.Core.Calls;

/// <summary>
///     Keeps each Call that a rep records here in a file of its own, apart from the snapshots and from other reps' work.
///     Nothing but the rep, or the server having a Call for a week, ever deletes one.
/// </summary>
public sealed class CallFiles(TabletSettings settings)
{
    /// <summary>Reads every Call of a rep. Unreadable is how many files are damaged. They stay where they are.</summary>
    public async Task<(List<CapturedCall> Calls, int Unreadable)> ReadAsync(string repId)
    {
        List<CapturedCall> calls = [];
        int unreadable = 0;
        string folder = FolderOf(repId);
        foreach (string path in Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : [])
        {
            try
            {
                CapturedCall? call = JsonSerializer.Deserialize(
                    await File.ReadAllBytesAsync(path), TabletJson.Default.CapturedCall);
                if (call?.RepId == repId)
                    calls.Add(call);
                else
                    unreadable++;
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
            {
                unreadable++;
            }
        }

        return (calls, unreadable);
    }

    public Task WriteAsync(CapturedCall call, byte[] content) => DeviceFile.WriteAsync(PathOf(call), content);

    public void Delete(CapturedCall call) => File.Delete(PathOf(call));

    private string FolderOf(string repId) => Path.Combine(settings.Folder, "calls", DeviceFile.NameFor(repId));

    private string PathOf(CapturedCall call) => Path.Combine(FolderOf(call.RepId), $"{call.Id:N}.json");
}

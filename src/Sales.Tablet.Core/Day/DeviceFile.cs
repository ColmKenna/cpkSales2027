using System.Security.Cryptography;
using System.Text;

namespace Sales.Tablet.Core.Day;

internal static class DeviceFile
{
    /// <summary>A name for what belongs to a rep, whose id can have characters that a file name can't.</summary>
    public static string NameFor(string repId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(repId)));

    /// <summary>Replaces a file. If the tablet stops halfway, the earlier one is still there.</summary>
    public static async Task WriteAsync(string path, byte[] content, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string unfinished = path + ".new";
        await using (var file = new FileStream(unfinished, FileMode.Create, FileAccess.Write))
        {
            await file.WriteAsync(content, cancellationToken);
            file.Flush(flushToDisk: true);
        }

        File.Move(unfinished, path, overwrite: true);
    }
}

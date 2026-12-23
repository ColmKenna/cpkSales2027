using System.Collections.Concurrent;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace Microsoft.Extensions.Hosting;

/// <summary>
///     Serves compressed copies of another provider's files. Each file is compressed the first time it is
///     asked for and kept in memory until it changes. Files that should not be compressed are not found.
/// </summary>
internal sealed class CompressedFileProvider(
    IFileProvider files,
    Func<string, bool> isCompressible,
    Func<Stream, Stream> createCompressor) : IFileProvider
{
    // Keyed by full path, because one file can be requested through many addresses. That keeps the number
    // of entries within the number of files.
    private readonly ConcurrentDictionary<string, CompressedFile> _compressed = new(StringComparer.OrdinalIgnoreCase);

    public IFileInfo GetFileInfo(string subpath)
    {
        if (!isCompressible(subpath))
            return new NotFoundFileInfo(subpath);

        IFileInfo source = files.GetFileInfo(subpath);
        if (!source.Exists || source.IsDirectory || source.PhysicalPath is null)
            return new NotFoundFileInfo(subpath);

        string path = Path.GetFullPath(source.PhysicalPath);
        if (_compressed.TryGetValue(path, out CompressedFile? compressed) && compressed.IsCopyOf(path, source))
            return compressed;

        return _compressed[path] = new CompressedFile(path, source, Compress(source));
    }

    public IDirectoryContents GetDirectoryContents(string subpath) => NotFoundDirectoryContents.Singleton;

    public IChangeToken Watch(string filter) => files.Watch(filter);

    private byte[] Compress(IFileInfo source)
    {
        using var output = new MemoryStream();
        using (Stream input = source.CreateReadStream())
        using (Stream compressor = createCompressor(output))
            input.CopyTo(compressor);

        return output.ToArray();
    }

    private sealed class CompressedFile(string path, IFileInfo source, byte[] content) : IFileInfo
    {
        private readonly long _sourceLength = source.Length;

        public bool Exists => true;
        public bool IsDirectory => false;
        public string? PhysicalPath => null;
        public string Name { get; } = source.Name;
        public DateTimeOffset LastModified { get; } = source.LastModified;
        public long Length => content.Length;

        public Stream CreateReadStream() => new MemoryStream(content, writable: false);

        // Compares the exact path as well, because some file systems treat names in another case as other files.
        public bool IsCopyOf(string otherPath, IFileInfo other) =>
            string.Equals(path, otherPath, StringComparison.Ordinal) &&
            LastModified == other.LastModified &&
            _sourceLength == other.Length;
    }
}

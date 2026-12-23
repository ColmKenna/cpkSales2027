using System.IO.Compression;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Primitives;

namespace Sales.Platform.IntegrationTests;

public sealed class StaticAssetCompressionTests : IAsyncLifetime
{
    private static readonly string Css = string.Concat(Enumerable.Repeat(".card { margin: 0; }\n", 200));
    private readonly string _root = Directory.CreateTempSubdirectory("static-assets-").FullName;
    private CountingFileProvider _files = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "site.css"), Css);
        await File.WriteAllBytesAsync(Path.Combine(_root, "logo.png"), [1, 2, 3]);
        _files = new CountingFileProvider(new PhysicalFileProvider(_root));

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.AddStaticAssetCompression();
        _app = builder.Build();
        _app.UsePrecompressedStaticFiles(new StaticFileOptions { FileProvider = _files });
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        _files.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData("br, gzip", "br")]
    [InlineData("br;q=0, gzip", "gzip")]
    public async Task Should_CompressEachFileOnce_When_ItIsRequestedAgain(string accepted, string expected)
    {
        foreach (string path in new[] { "/site.css", "/site.css?v=1", "//site.css", "/site.css" })
        {
            using HttpResponseMessage response = await GetAsync(path, accepted);

            Assert.Equal([expected], response.Content.Headers.ContentEncoding);
            Assert.Equal("text/css", response.Content.Headers.ContentType?.MediaType);
            Assert.Contains("Accept-Encoding", response.Headers.Vary);
            Assert.Equal(Css, await DecompressAsync(response));
        }

        Assert.Equal(1, _files.Reads);
    }

    [Fact]
    public async Task Should_ServeNewContent_When_FileChanges()
    {
        using HttpResponseMessage before = await GetAsync("/site.css", "br");
        await File.WriteAllTextAsync(Path.Combine(_root, "site.css"), Css + "/* changed */");

        using HttpResponseMessage after = await GetAsync("/site.css", "br");

        Assert.EndsWith("/* changed */", await DecompressAsync(after));
        Assert.NotEqual(before.Headers.ETag, after.Headers.ETag);
    }

    [Fact]
    public async Task Should_AnswerNotModified_When_BrowserHasTheCompressedFile()
    {
        using HttpResponseMessage first = await GetAsync("/site.css", "br");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/site.css");
        request.Headers.AcceptEncoding.ParseAdd("br");
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);

        using HttpResponseMessage second = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Theory]
    [InlineData("/site.css", "identity")]
    [InlineData("/logo.png", "br, gzip")]
    [InlineData("/missing.css", "br, gzip")]
    public async Task Should_LeaveRequestToTheNextHandler_When_NothingCanBeCompressed(string path, string accepted)
    {
        using HttpResponseMessage response = await GetAsync(path, accepted);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, _files.Reads);
    }

    private async Task<HttpResponseMessage> GetAsync(string path, string acceptEncoding)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("http://localhost" + path));
        request.Headers.AcceptEncoding.ParseAdd(acceptEncoding);
        return await _client.SendAsync(request);
    }

    private static async Task<string> DecompressAsync(HttpResponseMessage response)
    {
        Stream body = await response.Content.ReadAsStreamAsync();
        await using Stream decompressed = response.Content.Headers.ContentEncoding.Single() == "br"
            ? new BrotliStream(body, CompressionMode.Decompress)
            : new GZipStream(body, CompressionMode.Decompress);
        using var reader = new StreamReader(decompressed);
        return await reader.ReadToEndAsync();
    }

    private sealed class CountingFileProvider(PhysicalFileProvider inner) : IFileProvider, IDisposable
    {
        public int Reads { get; private set; }

        public IFileInfo GetFileInfo(string subpath) => new CountingFileInfo(inner.GetFileInfo(subpath), this);
        public IDirectoryContents GetDirectoryContents(string subpath) => inner.GetDirectoryContents(subpath);
        public IChangeToken Watch(string filter) => inner.Watch(filter);
        public void Dispose() => inner.Dispose();

        private sealed class CountingFileInfo(IFileInfo inner, CountingFileProvider owner) : IFileInfo
        {
            public bool Exists => inner.Exists;
            public bool IsDirectory => inner.IsDirectory;
            public DateTimeOffset LastModified => inner.LastModified;
            public long Length => inner.Length;
            public string Name => inner.Name;
            public string? PhysicalPath => inner.PhysicalPath;

            public Stream CreateReadStream()
            {
                owner.Reads++;
                return inner.CreateReadStream();
            }
        }
    }
}

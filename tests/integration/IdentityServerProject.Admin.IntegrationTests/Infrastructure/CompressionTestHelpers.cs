using System.IO.Compression;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

/// <summary>Shared Brotli and Gzip decompression helpers for static asset integration tests.</summary>
internal static class CompressionTestHelpers
{
    public static byte[] DecompressBrotli(byte[] compressed)
    {
        using MemoryStream input = new(compressed);
        using BrotliStream brotli = new(input, CompressionMode.Decompress);
        using MemoryStream output = new();
        brotli.CopyTo(output);
        return output.ToArray();
    }

    public static byte[] DecompressGzip(byte[] compressed)
    {
        using MemoryStream input = new(compressed);
        using GZipStream gzip = new(input, CompressionMode.Decompress);
        using MemoryStream output = new();
        gzip.CopyTo(output);
        return output.ToArray();
    }

    public static async Task<string> DecompressAsync(HttpResponseMessage response)
    {
        Stream body = await response.Content.ReadAsStreamAsync();
        await using Stream decompressed = response.Content.Headers.ContentEncoding.Single() == "br"
            ? new BrotliStream(body, CompressionMode.Decompress)
            : new GZipStream(body, CompressionMode.Decompress);
        using StreamReader reader = new(decompressed);
        return await reader.ReadToEndAsync();
    }
}

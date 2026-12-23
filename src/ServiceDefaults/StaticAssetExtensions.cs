using System.IO.Compression;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Microsoft.Extensions.Hosting;

/// <summary>
///     Opt-in static asset response compression and versioned cache-control middleware helpers
///     for Razor Pages hosts.
/// </summary>
public static class StaticAssetExtensions
{
    private const string ImmutableCacheControl = "public, max-age=31536000, immutable";
    private const string NoCacheControl = "no-cache";
    private const CompressionLevel AssetCompressionLevel = CompressionLevel.Optimal;

    /// <summary>
    ///     Registers Brotli and Gzip response compression configured for static assets over HTTPS.
    /// </summary>
    public static TBuilder AddStaticAssetCompression<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["text/javascript", "image/svg+xml"]);
        });

        builder.Services.Configure<BrotliCompressionProviderOptions>(options =>
            options.Level = AssetCompressionLevel);

        builder.Services.Configure<GzipCompressionProviderOptions>(options =>
            options.Level = AssetCompressionLevel);

        return builder;
    }

    /// <summary>
    ///     Serves static files with immutable caching when a non-empty <c>v</c> query parameter is present.
    ///     Those under <c>/css</c>, <c>/js</c> and <c>/lib</c> are compressed.
    /// </summary>
    public static WebApplication UseCompressedStaticAssets(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        StaticFileOptions staticFileOptions = new()
        {
            OnPrepareResponse = static context =>
            {
                bool hasVersionToken =
                    context.Context.Request.Query.TryGetValue("v", out StringValues version) &&
                    version.Any(static value => !string.IsNullOrWhiteSpace(value));

                context.Context.Response.Headers.CacheControl = hasVersionToken
                    ? ImmutableCacheControl
                    : NoCacheControl;
            }
        };

        app.UseWhen(
            static context => IsStaticAssetPath(context.Request.Path),
            branch => branch.UsePrecompressedStaticFiles(staticFileOptions));
        app.UseStaticFiles(staticFileOptions);

        return app;
    }

    /// <summary>
    ///     Answers requests for text files with a Brotli or Gzip copy, compressing each file only once.
    ///     Requests that accept neither, and other files, continue to the next middleware. Requires
    ///     <see cref="AddStaticAssetCompression{TBuilder}" />.
    /// </summary>
    public static IApplicationBuilder UsePrecompressedStaticFiles(
        this IApplicationBuilder app,
        StaticFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(options);

        IServiceProvider services = app.ApplicationServices;
        IResponseCompressionProvider negotiation = services.GetRequiredService<IResponseCompressionProvider>();
        IFileProvider files = options.FileProvider ?? services.GetRequiredService<IWebHostEnvironment>().WebRootFileProvider;
        IContentTypeProvider contentTypes = options.ContentTypeProvider ?? new FileExtensionContentTypeProvider();
        var textTypes = services.GetRequiredService<IOptions<ResponseCompressionOptions>>().Value.MimeTypes
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Serve("br", static output => new BrotliStream(output, AssetCompressionLevel, leaveOpen: true));
        Serve("gzip", static output => new GZipStream(output, AssetCompressionLevel, leaveOpen: true));
        return app;

        void Serve(string encoding, Func<Stream, Stream> createCompressor)
        {
            var compressedOptions = new StaticFileOptions
            {
                FileProvider = new CompressedFileProvider(files, IsText, createCompressor),
                ContentTypeProvider = contentTypes,
                OnPrepareResponse = context =>
                {
                    options.OnPrepareResponse(context);
                    context.Context.Response.Headers.ContentEncoding = encoding;
                    context.Context.Response.Headers.Append(HeaderNames.Vary, HeaderNames.AcceptEncoding);
                }
            };

            app.UseWhen(
                context => negotiation.GetCompressionProvider(context)?.EncodingName == encoding,
                branch => branch.UseStaticFiles(compressedOptions));
        }

        bool IsText(string path) =>
            contentTypes.TryGetContentType(path, out string? contentType) && textTypes.Contains(contentType);
    }

    private static bool IsStaticAssetPath(PathString path) =>
        path.StartsWithSegments("/css", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments("/js", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments("/lib", StringComparison.OrdinalIgnoreCase);
}

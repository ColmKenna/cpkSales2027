using Sales.Spa.Bff;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddStaticAssetCompression();

builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
});

builder.AddOidcClientAuthentication("sales-spa-bff", "Sales.Spa.Bff.Auth", options =>
{
    options.Events.OnRedirectToLogin = context =>
    {
        if (IsApiOrBffRequest(context.Request.Path))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }

        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        if (IsApiOrBffRequest(context.Request.Path))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }

        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
});

builder.AddSpaProxy();

WebApplication app = builder.Build();

if (!app.Environment.IsDevelopment())
    app.UseHsts();

app.UseDefaultSecurityHeaders();

app.UseHttpsRedirection();

StaticFileOptions staticFileOptions = new()
{
    OnPrepareResponse = context =>
    {
        bool isHashedAsset = context.Context.Request.Path.StartsWithSegments(
            "/assets",
            StringComparison.OrdinalIgnoreCase);

        context.Context.Response.Headers.CacheControl = isHashedAsset
            ? "public, max-age=31536000, immutable"
            : "no-cache";
    }
};

if (!app.Environment.IsDevelopment())
{
    app.UseWhen(
        context => !IsApiOrBffRequest(context.Request.Path),
        branch =>
        {
            branch.UseDefaultFiles();
            branch.UsePrecompressedStaticFiles(staticFileOptions);

            // Covers client-side routes, which are answered with index.html further on.
            branch.UseResponseCompression();
            branch.UseStaticFiles(staticFileOptions);
        });
}

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.RequireAntiCsrfHeader();

app.MapSessionEndpoints();

if (!app.Environment.IsDevelopment())
{
    app.MapFallbackToFile("index.html", staticFileOptions).AllowAnonymous();
}

app.MapSpaProxy();
app.MapDefaultEndpoints();

app.Run();

static bool IsApiOrBffRequest(PathString path) =>
    path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) ||
    path.StartsWithSegments("/bff", StringComparison.OrdinalIgnoreCase);

namespace Sales.Spa.Bff
{
    /// <summary>
    ///     Assembly marker type for <c>WebApplicationFactory&lt;SalesSpaBffEntryPoint&gt;</c>.
    /// </summary>
    public sealed class SalesSpaBffEntryPoint;
}

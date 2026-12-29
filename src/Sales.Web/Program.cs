using System.Net;
using System.Threading.RateLimiting;
using Duende.AccessTokenManagement.OpenIdConnect;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddStaticAssetCompression();
builder.AddOidcClientAuthentication("sales-web", "Sales.Web.Auth");

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.KnownProxies.Clear();
    options.KnownIPNetworks.Clear();
    foreach (string proxy in builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [])
        if (IPAddress.TryParse(proxy, out IPAddress? address))
            options.KnownProxies.Add(address);
    foreach (string network in builder.Configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [])
        if (System.Net.IPNetwork.TryParse(network, out System.Net.IPNetwork parsed))
            options.KnownIPNetworks.Add(parsed);

    if (options.KnownProxies.Count > 0 || options.KnownIPNetworks.Count > 0)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
        options.ForwardLimit = 1;
    }
    else
    {
        options.ForwardedHeaders = ForwardedHeaders.None;
    }
});

// Limit customer sign-in and invitation submissions per client IP before they reach the API,
// without charging customers for loading the form.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("customer-login", http => HttpMethods.IsPost(http.Request.Method)
        ? RateLimitPartition.GetSlidingWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "local",
            _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 24,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6
            })
        : RateLimitPartition.GetNoLimiter("read"));
});

builder.Services.AddMemoryCache();
builder.Services.AddSingleton<ApiInfoCache>();

builder.Services.AddHttpClient<SalesPublicApiClient>(client =>
{
    client.BaseAddress = new Uri("https+http://sales-api");
});

builder.Services.AddHttpClient<BuyerClient>(client => client.BaseAddress = new Uri("https://sales-api"))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

void AddAuthorizedApiClient<TClient>() where TClient : class =>
    builder.Services.AddHttpClient<TClient>(client =>
    {
        client.BaseAddress = new Uri("https+http://sales-api");
    })
    .AddUserAccessTokenHandler();

AddAuthorizedApiClient<SalesAuthorizedApiClient>();
AddAuthorizedApiClient<HeadOfficeGeographyClient>();
AddAuthorizedApiClient<HeadOfficeCustomerClient>();
AddAuthorizedApiClient<HeadOfficeLocationProfileClient>();
AddAuthorizedApiClient<HeadOfficeCatalogClient>();
AddAuthorizedApiClient<HeadOfficeRangeClient>();
AddAuthorizedApiClient<HeadOfficeDuplicateClient>();
AddAuthorizedApiClient<HeadOfficePriceTierClient>();
AddAuthorizedApiClient<HeadOfficePromotionClient>();
AddAuthorizedApiClient<HeadOfficeRestrictionGroupClient>();
AddAuthorizedApiClient<HeadOfficeOrdersClient>();
AddAuthorizedApiClient<HeadOfficeStockAllocationClient>();
AddAuthorizedApiClient<ManagerClient>();
AddAuthorizedApiClient<RepClient>();
AddAuthorizedApiClient<CustomerAccessClient>();

builder.Services.AddScoped<StaffAccessFilter>();
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/Staff");
    options.Conventions.AddFolderApplicationModelConvention("/Staff",
        page => page.Filters.Add(new ServiceFilterAttribute<StaffAccessFilter>()));
});

WebApplication app = builder.Build();

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseDefaultSecurityHeaders();

app.UseHttpsRedirection();
app.UseCompressedStaticAssets();

app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapRazorPages();
app.MapDefaultEndpoints();

app.Run();

namespace Sales.Web
{
    /// <summary>
    ///     Assembly marker type for <c>WebApplicationFactory&lt;SalesWebEntryPoint&gt;</c>.
    /// </summary>
    public sealed class SalesWebEntryPoint;
}

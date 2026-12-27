using Duende.AccessTokenManagement.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;
using Sales.Web.Services;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddStaticAssetCompression();
builder.AddOidcClientAuthentication("sales-web", "Sales.Web.Auth");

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

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseDefaultSecurityHeaders();

app.UseHttpsRedirection();
app.UseCompressedStaticAssets();

app.UseRouting();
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

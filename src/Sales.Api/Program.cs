using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Sales;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.SelfService;
using Sales.Api.Features.StockAllocation;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Targets;
using Sales.Api.Features.Visits;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddProblemDetails();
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
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("customer-login", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.AddOpenApi();

string authority = builder.Configuration["Auth:Authority"] ?? "https://localhost:7201";

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = authority;
        options.SaveToken = true;
        options.MapInboundClaims = false;
        options.TokenValidationParameters.ValidAudiences = ["api-resource"];
        options.TokenValidationParameters.NameClaimType = "name";
        options.TokenValidationParameters.RoleClaimType = "role";
    });

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();

    options.AddPolicy(SalesAuthPolicies.ApiScopePolicy, policy =>
        policy
            .RequireAuthenticatedUser()
            .RequireAssertion(context => SalesAuthPolicies.HasRequiredScope(context.User)));

    options.AddPolicy(SalesAuthPolicies.AdminApiScopePolicy, policy =>
        policy
            .RequireAuthenticatedUser()
            .RequireRole(SalesAuthPolicies.SysAdminRole)
            .RequireAssertion(context => SalesAuthPolicies.HasRequiredScope(context.User)));
});

builder.Services.AddHttpClient<StaffRoleClient>(client => client.BaseAddress = new Uri(authority))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

builder.AddSqlServerDbContext<OrderingDbContext>("OrderingDb");
builder.Services.AddHostedService<OrderingDatabaseInitializer>();

builder.Services.AddCatalogFeature();
builder.Services.AddCategoryFeature();
builder.Services.AddProductFeature();
builder.Services.AddRestrictionGroupFeature();
builder.Services.AddProductListFeature();
builder.Services.AddProductRangeFeature();
builder.Services.AddPriceTierFeature();
builder.Services.AddPromotionFeature();
builder.Services.AddGeographyFeature();
builder.Services.AddCustomerFeature();
builder.Services.AddContactFeature();
builder.Services.AddScoped<IOrderingMail, OrderingMail>();
builder.Services.AddLocationProfileFeature();
builder.Services.AddDirectoryTypeFeature();
builder.Services.AddLocationSetupFeature();
builder.Services.AddLocationThresholdFeature();
builder.Services.AddRestrictionPermissionFeature();
builder.Services.AddAssignedRangeFeature();
builder.Services.AddRepAllowanceFeature();
builder.Services.AddRepWorkingDayFeature();
builder.Services.AddCoverageFeature();
builder.Services.AddOrdersFeature();
builder.Services.AddVisitsFeature();
builder.Services.AddProspectingFeature();
builder.Services.AddStockAllocationFeature();
builder.Services.AddTargetsFeature();
builder.Services.AddTabletFeature();

WebApplication app = builder.Build();

app.UseForwardedHeaders();
app.UseExceptionHandler();

app.UseDefaultSecurityHeaders(includeFrameOptions: false);

app.UseHttpsRedirection();
app.UseSnapshotCompression();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapCustomerAuthentication();

if (app.Environment.IsDevelopment())
    app.MapOpenApi().AllowAnonymous();

app.MapGet("/api/v1/info", (TimeProvider timeProvider) => Results.Ok(new
    {
        service = "Sales.Api",
        architecture = "monolith",
        modules = new[] { "Catalog", "Orders" },
        serverTimeUtc = timeProvider.GetUtcNow()
    }))
    .AllowAnonymous()
    .WithTags("Platform");

app.MapGet("/api/v1/me", (ClaimsPrincipal user) =>
    {
        string? sub = user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier);
        string? name = user.FindFirstValue("name") ?? user.Identity?.Name;
        string[] roles = user.FindAll("role").Select(c => c.Value).Distinct(StringComparer.Ordinal).ToArray();
        string[] scopes = user.FindAll("scope")
            .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return Results.Ok(new { sub, name, roles, scopes });
    })
    .RequireAuthorization(SalesAuthPolicies.ApiScopePolicy)
    .WithTags("Platform");

RouteGroupBuilder staff = app.MapGroup("/api/v1/staff")
    .RequireAuthorization(SalesAuthPolicies.ApiScopePolicy)
    .WithTags("Staff");
staff.MapGet("/access", StaffAuthorization.GetAccessAsync);
RouteGroupBuilder headOffice = staff.MapGroup("/head-office").RequireStaffRole(StaffRoles.HeadOffice);
headOffice.MapGeographyEndpoints();
headOffice.MapTownMoveEndpoints();
headOffice.MapCustomerEndpoints();
headOffice.MapContactEndpoints();
headOffice.MapLocationProfileEndpoints();
headOffice.MapDirectoryTypeEndpoints();
headOffice.MapLocationSetupEndpoints();
headOffice.MapLocationThresholdEndpoints();
headOffice.MapLocationGapEndpoints();
headOffice.MapHeadOfficeClosureEndpoints();
headOffice.MapPermanentClosureEndpoints();
headOffice.MapCategoryEndpoints();
headOffice.MapProductEndpoints();
headOffice.MapRestrictionGroupEndpoints();
headOffice.MapProductListEndpoints();
headOffice.MapProductRangeEndpoints();
headOffice.MapRangeProposalEndpoints();
headOffice.MapDuplicateEndpoints();
headOffice.MapPriceTierEndpoints();
headOffice.MapPromotionEndpoints();
headOffice.MapHeadOfficeOrderEndpoints();
headOffice.MapStockAllocationEndpoints();
RouteGroupBuilder manager = staff.MapGroup("/manager").RequireStaffRole(StaffRoles.Manager);
manager.MapRestrictionPermissionEndpoints();
manager.MapAssignedRangeEndpoints();
manager.MapRepAllowanceEndpoints();
manager.MapRepWorkingDayEndpoints();
manager.MapCoverageEndpoints();
manager.MapTransferEndpoints();
manager.MapBatchEndpoints();
manager.MapSpecialistEndpoints();
manager.MapUnassignedLocationEndpoints();
manager.MapRepCoverageEndpoints();
manager.MapVisitPlanEndpoints();
manager.MapPlannedAbsenceEndpoints();
manager.MapTeamCoverEndpoints();
manager.MapTeamVisitEndpoints();
manager.MapScheduleConflictEndpoints();
manager.MapCampaignEndpoints();
manager.MapOneOffEndpoints();
manager.MapDueReasonTypeEndpoints();
manager.MapAbsenceVisitEndpoints();
manager.MapTargetEndpoints();
manager.MapCustomerAccess(manager: true);
manager.MapCustomerAccessDecisions();
RouteGroupBuilder rep = staff.MapGroup("/rep").RequireStaffRole(StaffRoles.Rep);
rep.MapRepHomeEndpoints();
rep.MapCycleEndEndpoints();
rep.MapRepLocationEndpoints();
rep.MapRepClosureEndpoints();
rep.MapCallEndpoints();
rep.MapDraftOrderEndpoints();
rep.MapMultiBranchOrderEndpoints();
rep.MapSavedRecordEndpoints();
rep.MapLeadEndpoints();
rep.MapProspectEndpoints();
rep.MapRepPerformanceEndpoints();
rep.MapSnapshotEndpoints();
rep.MapCapturedOrderEndpoints();
rep.MapCapturedMoveEndpoints();
rep.MapCapturedSequenceEndpoints();
rep.MapBranchOrderHandoverEndpoints();
rep.MapCapturedInvitationEndpoints();
rep.MapCapturedAccountRequestEndpoints();
rep.MapCapturedNotSuppliedEndpoints();
rep.MapCapturedClosureEndpoints();
rep.MapCapturedDurationEndpoints();
rep.MapCapturedDecisionEndpoints();
rep.MapCustomerAccess(manager: false);

app.MapCatalogEndpoints();
app.MapOrdersEndpoints();
app.MapDefaultEndpoints();

app.Run();

namespace Sales.Api
{
    /// <summary>
    ///     Assembly marker type for <c>WebApplicationFactory&lt;SalesApiEntryPoint&gt;</c>.
    /// </summary>
    public sealed class SalesApiEntryPoint;
}

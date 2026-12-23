using System.Net.Http.Headers;
using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Transforms;
using Yarp.ReverseProxy.Transforms.Builder;

namespace Sales.Spa.Bff;

/// <summary>
///     Forwards the browser app's /api requests to Sales.Api and, in development, all other pages to the React
///     dev server.
/// </summary>
internal static class SpaProxy
{
    private const string SalesApiClusterId = "sales-api";
    private const string SpaClientClusterId = "spa-client";
    // The one API route that forwards the user's access token; every other sales-api route is anonymous.
    private const string AuthenticatedApiRouteId = "api-route";

    public static void AddSpaProxy(this WebApplicationBuilder builder)
    {
        bool proxySpaDevServer = builder.Environment.IsDevelopment() &&
                                 builder.Configuration.GetValue("SpaDevServer:Enabled", true);

        builder.Services
            .AddReverseProxy()
            .LoadFromMemory(CreateRoutes(proxySpaDevServer), CreateClusters(proxySpaDevServer))
            .AddServiceDiscoveryDestinationResolver()
            .AddTransforms(AddCredentialTransforms);
    }

    public static void MapSpaProxy(this WebApplication app) =>
        app.MapReverseProxy(proxyPipeline =>
        {
            proxyPipeline.Use(async (context, next) =>
            {
                string routeId = context.GetReverseProxyFeature().Route.Config.RouteId;
                if (string.Equals(routeId, AuthenticatedApiRouteId, StringComparison.Ordinal) &&
                    context.User.Identity?.IsAuthenticated != true)
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }

                await next();
            });

            proxyPipeline.UseSessionAffinity();
            proxyPipeline.UseLoadBalancing();
            proxyPipeline.UsePassiveHealthChecks();
        });

    private static List<RouteConfig> CreateRoutes(bool proxySpaDevServer)
    {
        List<RouteConfig> routes =
        [
            new RouteConfig
            {
                RouteId = "api-public-info-route",
                ClusterId = SalesApiClusterId,
                Order = 1,
                Match = new RouteMatch
                {
                    Path = "/api/v1/info",
                    Methods = ["GET"]
                }
            },
            new RouteConfig
            {
                RouteId = "api-public-catalog-items-route",
                ClusterId = SalesApiClusterId,
                Order = 1,
                Match = new RouteMatch
                {
                    Path = "/api/v1/catalog/items",
                    Methods = ["GET"]
                }
            },
            new RouteConfig
            {
                RouteId = "api-public-catalog-item-route",
                ClusterId = SalesApiClusterId,
                Order = 1,
                Match = new RouteMatch
                {
                    Path = "/api/v1/catalog/items/{id}",
                    Methods = ["GET"]
                }
            },
            new RouteConfig
            {
                RouteId = AuthenticatedApiRouteId,
                ClusterId = SalesApiClusterId,
                Order = 10,
                Match = new RouteMatch { Path = "/api/{**catch-all}" }
            }
        ];

        if (proxySpaDevServer)
        {
            routes.Add(new RouteConfig
            {
                RouteId = "spa-dev-route",
                ClusterId = SpaClientClusterId,
                Order = int.MaxValue,
                Match = new RouteMatch { Path = "/{**catch-all}" }
            });
        }

        return routes;
    }

    private static List<ClusterConfig> CreateClusters(bool proxySpaDevServer)
    {
        List<ClusterConfig> clusters =
        [
            new ClusterConfig
            {
                ClusterId = SalesApiClusterId,
                Destinations = new Dictionary<string, DestinationConfig>
                {
                    ["default"] = new() { Address = "https+http://sales-api" }
                }
            }
        ];

        if (proxySpaDevServer)
        {
            clusters.Add(new ClusterConfig
            {
                ClusterId = SpaClientClusterId,
                Destinations = new Dictionary<string, DestinationConfig>
                {
                    ["default"] = new() { Address = "http://sales-spa-client" }
                }
            });
        }

        return clusters;
    }

    private static void AddCredentialTransforms(TransformBuilderContext transformBuilderContext)
    {
        if (!string.Equals(transformBuilderContext.Route.ClusterId, SalesApiClusterId, StringComparison.Ordinal))
            return;

        if (!string.Equals(transformBuilderContext.Route.RouteId, AuthenticatedApiRouteId, StringComparison.Ordinal))
        {
            transformBuilderContext.AddRequestTransform(transformContext =>
            {
                // Never forward the BFF session cookie or any Authorization header on public anonymous routes.
                transformContext.ProxyRequest.Headers.Remove("Cookie");
                transformContext.ProxyRequest.Headers.Remove("Authorization");
                return ValueTask.CompletedTask;
            });
            return;
        }

        transformBuilderContext.AddRequestTransform(async transformContext =>
        {
            // Never forward the BFF session cookie or any client-supplied Authorization header downstream to the API.
            transformContext.ProxyRequest.Headers.Remove("Cookie");
            transformContext.ProxyRequest.Headers.Remove("Authorization");

            if (transformContext.HttpContext.User.Identity?.IsAuthenticated == true)
            {
                IUserTokenManager tokenManager =
                    transformContext.HttpContext.RequestServices.GetRequiredService<IUserTokenManager>();

                TokenResult<UserToken> tokenResult = await tokenManager.GetAccessTokenAsync(
                    transformContext.HttpContext.User,
                    ct: transformContext.CancellationToken);

                if (tokenResult.Succeeded && !string.IsNullOrWhiteSpace(tokenResult.Token.AccessToken))
                    transformContext.ProxyRequest.Headers.Authorization =
                        new AuthenticationHeaderValue("Bearer", tokenResult.Token.AccessToken);
            }
        });
    }
}

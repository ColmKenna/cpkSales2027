using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Sales.Api.UnitTests;

/// <summary>What a page model of Sales.Web needs to handle a request without a server.</summary>
internal static class PageModelSetup
{
    /// <summary>A client for the API, whose every request this function answers.</summary>
    internal static HttpClient CreateApi(Func<HttpRequestMessage, HttpResponseMessage> send) =>
        new(new StubHandler(send)) { BaseAddress = new Uri("https://sales.test") };

    /// <param name="page">The path that the page's navigation goes by.</param>
    /// <param name="method">The method of the request, for a page model that asks for it.</param>
    internal static PageContext CreatePageContext(string page, string? method = null)
    {
        var http = new DefaultHttpContext();
        if (method is not null)
            http.Request.Method = method;
        return new PageContext
        {
            HttpContext = http,
            ActionDescriptor = new CompiledPageActionDescriptor { ViewEnginePath = page }
        };
    }

    internal static HttpResponseMessage JsonResponse<T>(T value) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
        };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(send(request));
    }
}

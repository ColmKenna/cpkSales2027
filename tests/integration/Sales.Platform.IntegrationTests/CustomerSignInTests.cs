using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class CustomerSignInTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Password = "My long passphrase";

    /// <summary>What a buyer can ask for before they are signed in. Every other endpoint has to check the session itself.</summary>
    private static readonly string[] Open =
        ["/api/v1/customer/invitation/{action}", "/api/v1/customer/sign-in", "/api/v1/customer/sign-out"];

    [Theory]
    [InlineData(null)]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    public async Task Should_RefuseEveryOtherEndpoint_When_TheSessionIsMissingOrUnknown(string? session)
    {
        RouteEndpoint[] endpoints =
        [
            .. site.ApiServices.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
                .Where(endpoint => PathOf(endpoint).StartsWith("/api/v1/customer/", StringComparison.Ordinal))
        ];
        Assert.Equal(Open.Order(), endpoints.Select(PathOf).Intersect(Open).Order());
        using HttpClient api = site.Api();
        if (session is not null)
            api.DefaultRequestHeaders.Add("X-Customer-Session", session);

        List<string> answered = [];
        foreach (RouteEndpoint endpoint in endpoints.ExceptBy(Open, PathOf))
        {
            string method = Assert.Single(endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods);
            string path = PathOf(endpoint)
                .Replace(":int}", "}", StringComparison.Ordinal)
                .Replace(":guid}", "}", StringComparison.Ordinal);
            path = endpoint.RoutePattern.Parameters.Aggregate(path, (filled, parameter) => filled.Replace(
                $"{{{parameter.Name}}}",
                parameter.ParameterPolicies.Any(policy => policy.Content == "guid") ? $"{Guid.NewGuid()}" : "1",
                StringComparison.Ordinal));
            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            if (method != HttpMethods.Get)
                request.Content = JsonContent.Create(new { });
            using HttpResponseMessage response = await api.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.Unauthorized)
                answered.Add($"{method} {path}: {(int)response.StatusCode}");
        }

        Assert.Empty(answered);

        static string PathOf(RouteEndpoint endpoint) => $"/{endpoint.RoutePattern.RawText?.Trim('/')}";
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task InvitationHonoursExpiryAndContactStatus(bool expired, bool assigned)
    {
        var (rep, location) = await site.AddRepAsync();
        var manager = site.CreateAccount([StaffRoles.Manager]);
        await using var scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<ContactStore>();
        int customer = await db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
        int id = (await store.AddAsync(customer, location, "Buyer")).Contact!.Id;
        if (!assigned)
        {
            var assignment = await db.TerritoryAssignments.SingleAsync(a => a.LocationId == location);
            assignment.EndedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }
        using var api = site.Api(manager);
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            $"/api/v1/staff/manager/locations/{location}/online-ordering",
            new { contactId = id, email = "buyer@example.org" }));
        Assert.True(site.Mail.Messages.TryDequeue(out var invitation));
        string[] parts = invitation.Path.Split("#code=");
        string path = parts[0];
        string code = parts[1];
        if (expired)
        {
            var account = await db.CustomerAccesses.SingleAsync(a => a.ContactId == id);
            account.ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        using var browser = site.Browser();
        string entry = await ReadAsync(browser, path);
        Assert.Contains("invitation.js", entry);
        string form = await PostPageAsync(browser, path, entry, ("Code", code));
        if (expired)
        {
            Assert.Contains("Request a new invitation", form);
            for (int attempt = 0; attempt < 2; attempt++)
                Assert.Contains("request is with our team", await PostPageAsync(browser, path, form,
                    ("Code", code), ("operation", "renew")));
            using var owner = site.Browser(assigned ? rep : manager);
            string queue = assigned ? "/rep/home" : "/manager/online-ordering";
            string requests = await ReadAsync(owner, queue);
            Assert.Equal(2, requests.Split("Send new invitation").Length);
            if (assigned)
                Assert.Contains("<summary>1 expired invitation</summary>", requests);
            using var other = site.Browser(assigned ? manager : rep);
            Assert.DoesNotContain("Send new invitation", await ReadAsync(other, assigned ? "/manager/online-ordering" : "/rep/home"));
            await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(owner, queue + "?handler=Renew",
                requests, ("contactId", id.ToString())));
            Assert.True(site.Mail.Messages.TryDequeue(out var replacement));
            Assert.NotEqual(invitation.Path, replacement.Path);
            Assert.Contains("no longer available", await PostPageAsync(browser, path, entry, ("Code", code)));
            Assert.Contains("Create a password", await PostPageAsync(browser, path, entry,
                ("Code", replacement.Path.Split("#code=")[1])));
            Assert.DoesNotContain("Send new invitation", await ReadAsync(owner, queue));
            return;
        }

        Assert.Contains("Create a password", form);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, path, form,
            ("Code", code), ("operation", "accept"), ("password", Password)));
        string welcome = await ReadAsync(browser, "/customer");
        Assert.Contains("Welcome, Buyer", welcome);
        Assert.Contains("no longer available", await PostPageAsync(browser, path, form,
            ("Code", code), ("operation", "accept"), ("password", Password)));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, "/customer?handler=SignOut", welcome));
        await AssertStatusAsync(HttpStatusCode.Redirect, browser.GetAsync("/customer"));
        string login = await ReadAsync(browser, "/customer/sign-in");
        Assert.Contains("Unable to sign in", await PostPageAsync(browser, "/customer/sign-in", login,
            ("contactId", id.ToString()), ("password", Password + "wrong")));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, "/customer/sign-in", login,
            ("contactId", id.ToString()), ("password", Password)));
        Assert.Contains("Welcome, Buyer", await ReadAsync(browser, "/customer"));
        await store.SetActiveAsync(customer, location, id, false);
        await AssertStatusAsync(HttpStatusCode.Redirect, browser.GetAsync("/customer"));
        await store.SetActiveAsync(customer, location, id, true);
        await AssertStatusAsync(HttpStatusCode.Redirect, browser.GetAsync("/customer"));
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

/// <summary>Follows a restricted product through everything that a rep can open, before and after a manager acts.</summary>
public sealed class RestrictedProductTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Rep = "/api/v1/staff/rep";

    [Fact]
    public async Task Should_HideTheProductOnTheNextRequest_When_AManagerRemovesThePermission()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        rep.Name = "Colm Walsh";
        Guid product = Assert.Single(await site.AddProductsAsync("Codeine linctus"));
        await site.RestrictAsync(product);
        int group = await ReadGroupAsync(product);
        using HttpClient manager = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        string permissions = $"/manager/rep-permissions/{rep.Subject}";
        string hub = $"/rep/locations/{location}";
        string[] lists =
        [
            $"{Rep}/products?search=codeine",
            $"{Rep}/products/named?id={product}",
            $"{Rep}/locations/{location}/suggested-stock"
        ];
        using HttpClient api = site.Api(rep);
        using HttpClient browser = site.Browser(rep);
        Assert.DoesNotContain("Codeine", await api.GetStringAsync(lists[0]));

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            manager, $"{permissions}?handler=Grant", await manager.GetStringAsync(permissions), ("groupId", $"{group}")));

        int call = await RecordCallAsync(api, location, product);
        int pending = await StartOrderAsync(api, location, product);
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            $"{Rep}/locations/{location}/orders/{pending}/submission",
            new { lines = new[] { new { productId = product, quantity = 4, unitPrice = 1m } } }));
        int draft = await StartOrderAsync(api, location, product);
        foreach (string list in lists)
            Assert.Contains("Codeine linctus", await api.GetStringAsync(list));
        Assert.Contains("Codeine linctus", await ReadAsync(browser, $"{hub}/orders/{draft}?search=codeine"));

        string question = await manager.GetStringAsync($"{permissions}?removeId={group}");
        Assert.Contains(
            "immediately. 1 line already on a Draft order will be flagged as unavailable to Colm Walsh. " +
            "Submitted Pending orders are unaffected.",
            Regex.Replace(WebUtility.HtmlDecode(question), @"\s+", " "));
        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(manager, $"{permissions}?handler=Remove", question, ("groupId", $"{group}")));

        foreach (string list in lists)
            Assert.DoesNotContain("Codeine", await api.GetStringAsync(list));
        string[] pages =
        [
            "/rep/home", hub, $"{hub}/calls/{call}", $"{hub}/calls/{call}/edit",
            $"{hub}/calls/new?channel=InPerson",
            $"{hub}/calls/new?followUpOf={call}", $"{hub}/orders?search=linctus", $"{hub}/orders/{draft}?search=linctus",
            $"{hub}/orders/{draft}?tab=low", $"{hub}/orders/{draft}?tab=review",
            $"{hub}/orders/{pending}?tab=review", $"{hub}/orders/{pending}/details"
        ];
        foreach (string page in pages)
            Assert.DoesNotContain("Codeine", await ReadAsync(browser, page));

        string form = await ReadAsync(browser, $"{hub}/calls/new");
        Assert.DoesNotContain("Codeine", await PostPageAsync(browser, $"{hub}/calls/new?handler=PickProducts&note=0", form,
            ("SubmissionId", Guid.NewGuid().ToString()), ("CompetitorNotes[0].Link", "Products"),
            ("CompetitorNotes[0].ProductIds", $"{product}"), ("NoteProductSearch", "linctus"),
            ("Stock[0].ProductId", $"{product}"), ("Stock[0].Count", "2")));
        Assert.Contains("Products: Unavailable product", await ReadAsync(browser, $"{hub}/calls/{call}"));

        string flagged = await ReadAsync(browser, $"{hub}/orders/{draft}?tab=review");
        Assert.Contains("No longer available to you", flagged);
        Assert.DoesNotContain("Submit Order</button>", flagged);
        await AssertStatusAsync(HttpStatusCode.UnprocessableEntity, SaveCallAsync(api, location, product));

        // What was submitted while the rep had permission goes ahead as it was.
        string kept = await ReadAsync(browser, $"{hub}/orders/{pending}/details");
        Assert.Contains("<h2>Pending</h2>", kept);
        Assert.Matches(@"4 at .1\.00 each: <strong>.4\.00</strong>", kept);
    }

    [Fact]
    public async Task Should_KeepTheProductFromEveryone_When_TheyUseThePublicCatalogue()
    {
        Guid product = Assert.Single(await site.AddProductsAsync("Public codeine"));
        const string items = "/api/v1/catalog/items";
        using HttpClient anyone = site.Api();
        using HttpClient customer = site.Api(site.CreateAccount([]));
        var order = new { catalogItemId = product, quantity = 1 };
        await AssertStatusAsync(HttpStatusCode.OK, anyone.GetAsync($"{items}/{product}"));
        await AssertStatusAsync(HttpStatusCode.Created, customer.PostAsJsonAsync("/api/v1/orders", order));

        await site.RestrictAsync(product);

        Assert.DoesNotContain("Public codeine", await anyone.GetStringAsync($"{items}?limit=200"));
        await AssertStatusAsync(HttpStatusCode.NotFound, anyone.GetAsync($"{items}/{product}"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, customer.PostAsJsonAsync("/api/v1/orders", order));

        // An order that was placed before keeps its product.
        Assert.Contains("Public codeine", await customer.GetStringAsync("/api/v1/orders"));
    }

    private async Task<int> RecordCallAsync(HttpClient api, int location, Guid product)
    {
        using HttpResponseMessage saved = await SaveCallAsync(api, location, product);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Calls
            .Where(call => call.LocationId == location).Select(call => call.Id).SingleAsync();
    }

    private static Task<HttpResponseMessage> SaveCallAsync(HttpClient api, int location, Guid product) =>
        api.PostAsJsonAsync($"{Rep}/locations/{location}/calls", new
        {
            submissionId = Guid.NewGuid(),
            channel = "InPerson",
            pitchNotes = "Spring range",
            stock = new[] { new { productId = product, count = 2, isLow = true } },
            competitorNotes = new[] { new { text = "Own brand", link = "Products", productIds = new[] { product } } }
        });

    private async Task<int> StartOrderAsync(HttpClient api, int location, Guid product)
    {
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            $"{Rep}/locations/{location}/orders",
            new { submissionId = Guid.NewGuid(), productId = product, quantity = 4 }));
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationOrders
            .Where(order => order.LocationId == location && order.State == LocationOrderState.Draft)
            .Select(order => order.Id).SingleAsync();
    }

    private async Task<int> ReadGroupAsync(Guid product)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems
            .Where(item => item.Id == product).Select(item => item.RestrictionGroupId!.Value).SingleAsync();
    }
}

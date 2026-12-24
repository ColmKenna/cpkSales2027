using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class OrderEntryTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_SubmitTheOrder_When_TheRepHasReviewedIt()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync("Dressing large", "Dressing small");
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/orders";
        Assert.Contains($@"href=""{page}"">New Order</a>", await ReadAsync(browser, $"/rep/locations/{location}"));

        string pad = await ReadAsync(browser, $"{page}?search=dressing");
        Assert.Contains("2 products", pad);
        Assert.Contains($"{page}?tab=low", pad);
        Assert.DoesNotMatch(@"(href|action)=""""", pad);
        Assert.Contains(">Add to order</a>", pad);
        Assert.DoesNotContain("<dialog", pad);
        Assert.Contains("No Call has been recorded here yet", await ReadAsync(browser, $"{page}?tab=low"));
        Assert.Contains("There are no products on this Order yet.", await ReadAsync(browser, $"{page}?tab=review"));

        string popover = await ReadAsync(browser, $"{page}?search=dressing&productId={products[0]}");
        Assert.Contains("Dressing large</h2>", popover);
        Assert.DoesNotMatch(@"(href|action)=""""", popover);
        Assert.Contains($@"name=""OrderQuantity"" id=""order-{products[0]}""", popover);
        Assert.DoesNotMatch(@"name=""OrderQuantity""[^>]*value=""[^""]", popover);
        string set = $"{page}?handler=Set&search=dressing&productId={products[0]}";
        (string, string) id = ("SubmissionId", Guid.NewGuid().ToString());
        string refused = await PostPageAsync(browser, set, popover, id, ("OrderQuantity", "1.5"));
        Assert.Contains("Enter a whole number, 1 or more", refused);
        Assert.Contains(@"value=""1.5""", refused);
        Assert.Contains(id.Item2, refused);
        Assert.Empty(await ReadOrdersAsync(location));

        // Sent twice, as by a double click.
        string draft = "";
        for (int i = 0; i < 2; i++)
            draft = await RedirectAsync(PostAsync(browser, set, popover, id, ("OrderQuantity", "12")));
        LocationOrder order = Assert.Single(await ReadOrdersAsync(location));
        Assert.StartsWith($"{page}/{order.Id}?", draft);
        Assert.Contains("search=dressing", draft);
        Assert.EndsWith($"#product-{products[0]}", draft);
        Assert.Contains(">On order (12)</a>", await ReadAsync(browser, draft));
        foreach (string home in new[] { "/rep/home", $"/rep/locations/{location}" })
            Assert.Contains($@"href=""{page}/{order.Id}?tab=review""", await ReadAsync(browser, home));

        string review = $"{page}/{order.Id}?tab=review";
        string html = await ReadAsync(browser, review);
        Assert.Matches(@"12 at .1\.00 each \(base price\): <strong>.12\.00</strong>", html);
        Assert.Matches(@"Total without tax: <strong>.12\.00</strong>", html);
        (string, string)[] reviewed = Reviewed(products[0], 12);

        // A price that changed after the page opened is shown before anything is submitted.
        await SetPriceAsync(products[0], 1.25m);
        string submit = $"{page}/{order.Id}?handler=Submit&tab=review";
        string changed = await PostPageAsync(browser, submit, html, reviewed);
        Assert.Contains("The Order was not submitted, because it or its prices changed", changed);
        Assert.Contains("15.00", changed);
        reviewed[2] = ("Reviewed[0].UnitPrice", "1.25");
        for (int i = 0; i < 2; i++)
            Assert.Equal($"/rep/locations/{location}", await RedirectAsync(PostAsync(browser, submit, changed, reviewed)));

        LocationOrder submitted = Assert.Single(await ReadOrdersAsync(location));
        Assert.Equal(LocationOrderState.Pending, submitted.State);
        Assert.Equal(1.25m, Assert.Single(submitted.Lines).UnitPrice);
        string hub = await ReadAsync(browser, $"/rep/locations/{location}");
        Assert.Contains($"Order {order.Id} submitted. It is Pending until the next order cut-off.", hub);
        Assert.Contains($"Order {order.Id}: <strong>Pending</strong>", hub);
        Assert.DoesNotContain("Continue", hub);

        // Going back to it leads to the location, which says why.
        Assert.Equal($"/rep/locations/{location}", await RedirectAsync(browser.GetAsync(review)));
        Assert.Contains("You can no longer change an Order here", await ReadAsync(browser, $"/rep/locations/{location}"));
    }

    [Fact]
    public async Task Should_ShowWhereEachLowProductStands_When_TheOrderChanges()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Lotion plain"));
        await AddLowAsync(rep, location, product);
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/orders";
        string html = await ReadAsync(browser, $"{page}?tab=low");
        Assert.Contains("Low (1)", html);
        Assert.Contains("<div>Not added</div>", html);
        Assert.Contains("Stock: <strong>2, Low</strong>", await ReadAsync(browser, $"{page}?tab=low&productId={product}"));

        string low = await RedirectAsync(PostAsync(
            browser, $"{page}?handler=Set&tab=low&productId={product}",
            await ReadAsync(browser, $"{page}?tab=low&productId={product}"),
            ("SubmissionId", Guid.NewGuid().ToString()), ("OrderQuantity", "4")));
        Assert.Contains("tab=low", low);
        Assert.Contains("<div>Added (4)</div>", await ReadAsync(browser, low));

        int order = Assert.Single(await ReadOrdersAsync(location)).Id;
        string review = await ReadAsync(browser, $"{page}/{order}?tab=review");
        await RedirectAsync(PostAsync(browser, $"{page}/{order}?handler=Remove&tab=review&productId={product}", review));
        Assert.Contains("<div>Removed</div>", await ReadAsync(browser, $"{page}/{order}?tab=low"));
        Assert.Empty(Assert.Single(await ReadOrdersAsync(location)).Lines);
    }

    [Fact]
    public async Task Should_AskTheRepToRemoveAProduct_When_ItIsNoLongerAvailable()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Hidden balm"));
        using HttpClient api = site.Api(rep);
        await StartAsync(api, location, product);
        int order = Assert.Single(await ReadOrdersAsync(location)).Id;
        await site.RestrictAsync(product);
        using HttpClient browser = site.Browser(rep);

        string review = await ReadAsync(browser, $"/rep/locations/{location}/orders/{order}?tab=review");

        Assert.Contains("No longer available to you", review);
        Assert.DoesNotContain("Hidden balm", review);
        Assert.DoesNotContain("Submit Order</button>", review);
        Assert.Contains("The Order was not submitted. Something on this page is no longer available to you.",
            await PostPageAsync(browser, $"/rep/locations/{location}/orders/{order}?handler=Submit&tab=review",
                review, Reviewed(product, 1)));
        Assert.DoesNotContain("<dialog", await ReadAsync(
            browser, $"/rep/locations/{location}/orders/{order}?tab=review&productId={product}"));
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_TheCallerOrTheOrderIsInvalid()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Refused tonic"));
        using HttpClient api = site.Api(rep);
        await StartAsync(api, location, product);
        int order = Assert.Single(await ReadOrdersAsync(location)).Id;
        string orders = $"/api/v1/staff/rep/locations/{location}/orders";
        string line = $"{orders}/{order}/lines/{product}";
        string submission = $"{orders}/{order}/submission";
        object reviewed = new { lines = new[] { new { productId = product, quantity = 1, unitPrice = 1m } } };

        using HttpClient anonymous = site.Api();
        await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.GetAsync(orders));
        using HttpClient manager = site.Api(site.CreateAccount(["Sales Manager", "Head Office User"]));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.GetAsync($"{orders}/{order}"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.PostAsJsonAsync(submission, reviewed));
        using HttpClient stranger = site.Api(site.CreateAccount(["Field Salesperson"]));
        await AssertStatusAsync(HttpStatusCode.Conflict, stranger.GetAsync(orders));
        await AssertStatusAsync(HttpStatusCode.NotFound, stranger.GetAsync($"{orders}/{order}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, stranger.PutAsJsonAsync(line, new { quantity = 2 }));
        await AssertStatusAsync(HttpStatusCode.NotFound, stranger.DeleteAsync(line));
        await AssertStatusAsync(HttpStatusCode.NotFound, stranger.PostAsJsonAsync(submission, reviewed));

        foreach (int quantity in new[] { 0, -1, 100_000 })
        {
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync(line, new { quantity }));
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(
                orders, new { submissionId = Guid.NewGuid(), productId = product, quantity }));
        }

        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(
            orders, new { submissionId = Guid.Empty, productId = product, quantity = 1 }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(submission, new { }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(submission, new { lines = Array.Empty<object>() }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(submission, new { lines = new object?[] { null } }));
        await AssertStatusAsync(HttpStatusCode.PreconditionFailed, api.PostAsJsonAsync(
            submission, new { lines = new[] { new { productId = product, quantity = 1, unitPrice = 2m } } }));
        LocationOrder stored = Assert.Single(await ReadOrdersAsync(location));
        Assert.Equal((LocationOrderState.Draft, 1), (stored.State, Assert.Single(stored.Lines).Quantity));
    }

    private static (string, string)[] Reviewed(Guid product, int quantity) =>
    [
        ("Reviewed[0].ProductId", product.ToString()), ("Reviewed[0].Quantity", $"{quantity}"),
        ("Reviewed[0].UnitPrice", "1.00")
    ];

    private static async Task<string> RedirectAsync(Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }

    private static Task StartAsync(HttpClient api, int location, Guid product) => AssertStatusAsync(
        HttpStatusCode.OK,
        api.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/orders",
            new { submissionId = Guid.NewGuid(), productId = product, quantity = 1 }));

    private async Task AddLowAsync(StaffSite.Account rep, int location, Guid product)
    {
        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/calls",
            new
            {
                submissionId = Guid.NewGuid(),
                channel = "Phone",
                stock = new[] { new { productId = product, count = 2, isLow = true } }
            }));
    }

    private async Task SetPriceAsync(Guid product, decimal price)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems
            .Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.UnitPrice, price));
    }

    private async Task<List<LocationOrder>> ReadOrdersAsync(int location)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationOrders.AsNoTracking()
            .Include(order => order.Lines).Where(order => order.LocationId == location).ToListAsync();
    }
}

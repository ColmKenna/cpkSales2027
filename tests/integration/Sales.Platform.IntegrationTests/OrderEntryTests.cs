using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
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
        Assert.Matches(@"12 at .1\.00 each — base price: <strong>.12\.00</strong>", html);
        Assert.Matches(@"Total without tax: <strong>.12\.00</strong>", html);
        (string, string)[] reviewed = Reviewed(products[0], 12);

        // A price that changed after the page opened is shown before anything is submitted.
        await SetPriceAsync(products[0], 1.25m);
        string submit = $"{page}/{order.Id}?handler=Submit&tab=review";
        string changed = await PostPageAsync(browser, submit, html, reviewed);
        Assert.Contains("The Order was not submitted, because it, its prices or its offers changed", changed);
        Assert.Contains("15.00", changed);
        reviewed[2] = ("Reviewed[0].UnitPrice", "1.25");
        for (int i = 0; i < 2; i++)
            Assert.Equal($"/rep/locations/{location}", await RedirectAsync(PostAsync(browser, submit, changed, reviewed)));

        LocationOrder submitted = Assert.Single(await ReadOrdersAsync(location));
        Assert.Equal(LocationOrderState.Pending, submitted.State);
        Assert.Equal(1.25m, Assert.Single(submitted.Lines).UnitPrice);
        string hub = await ReadAsync(browser, $"/rep/locations/{location}");
        Assert.Contains($"Order {order.Id} submitted. It is Pending until the next order cut-off, and you can edit or cancel it until then.", hub);
        Assert.Contains($"Order {order.Id}: <strong>Pending</strong>", hub);
        Assert.DoesNotContain("Continue", hub);
    }

    [Fact]
    public async Task Should_EditAndCancelTheOrder_When_ItIsPending()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync("Splint long", "Splint short");
        using HttpClient api = site.Api(rep);
        await StartAsync(api, location, products[0]);
        int order = Assert.Single(await ReadOrdersAsync(location)).Id;
        using HttpClient browser = site.Browser(rep);
        string hub = $"/rep/locations/{location}";
        string page = $"{hub}/orders/{order}";
        string draft = await ReadAsync(browser, $"{page}?tab=review");
        await RedirectAsync(PostAsync(browser, $"{page}?handler=Submit&tab=review", draft, Reviewed(products[0], 1)));
        await SetPriceAsync(products[0], 5m);
        foreach (string home in new[] { "/rep/home", hub })
            Assert.Matches($@"aria-label=""Edit Order {order}""[^>]*>Edit</a>", await ReadAsync(browser, home));

        string review = await ReadAsync(browser, $"{page}?tab=review");
        Assert.Contains("This Order is Pending.", review);
        Assert.Matches(@"1 at .1\.00 each \(fixed price\)", review);
        Assert.DoesNotContain("Submit Order</button>", review);
        Assert.DoesNotContain("Cancel Order</button>", review);

        // A page from before the order was submitted changes nothing.
        (string, string)[] stale = [("WasPending", "false"), ("OrderQuantity", "50"), ("SeenPrice", "1.00")];
        string set = $"{page}?handler=Set&tab=review&productId={products[0]}";
        Assert.Equal(hub, await RedirectAsync(PostAsync(browser, set, draft, stale)));
        Assert.Contains("Nothing was saved. It was submitted", await ReadAsync(browser, hub));

        // The popover offers a product that is on the order at its fixed price, and others at today's.
        string popover = await ReadAsync(browser, $"{page}?tab=review&productId={products[0]}");
        Assert.Contains(@"name=""WasPending"" value=""true""", popover);
        Assert.Matches(@"name=""SeenPrice"" value=""1(\.0+)?""", popover);
        await RedirectAsync(PostAsync(browser, set, popover, ("WasPending", "true"), ("OrderQuantity", "3")));
        string add = $"{page}?handler=Set&search=splint&productId={products[1]}";
        await SetPriceAsync(products[1], 2m);
        Assert.Contains("the price of the product or how it is sold changed", await PostPageAsync(
            browser, add, popover, ("WasPending", "true"), ("SeenPrice", "1.00"), ("OrderQuantity", "4")));
        await RedirectAsync(PostAsync(
            browser, add, popover, ("WasPending", "true"), ("SeenPrice", "2.00"), ("OrderQuantity", "4")));
        LocationOrder edited = Assert.Single(await ReadOrdersAsync(location));
        Assert.Equal(LocationOrderState.Pending, edited.State);
        Assert.Equal(new[] { (products[0], 3m, 1m), (products[1], 4m, 2m) }.ToHashSet(),
            edited.Lines.Select(line => (line.ProductId, line.Quantity, line.UnitPrice!.Value)).ToHashSet());

        // The last product cannot go, so the page offers to cancel the order.
        await RedirectAsync(PostAsync(
            browser, $"{page}?handler=Remove&tab=review&productId={products[1]}", review, ("WasPending", "true")));
        string last = await PostPageAsync(
            browser, $"{page}?handler=Remove&tab=review&productId={products[0]}", review, ("WasPending", "true"));
        Assert.Contains("a submitted Order needs at least one", last);
        Assert.Contains($"Cancel Order {order}?</h2>", last);
        Assert.Contains("Keep Order</a>", last);

        for (int i = 0; i < 2; i++)
            Assert.Equal(hub, await RedirectAsync(PostAsync(browser, $"{page}?handler=Cancel&tab=review", last)));
        string cancelled = await ReadAsync(browser, hub);
        Assert.Contains($"Order {order} cancelled.", cancelled);
        Assert.Contains($"Order {order}: <strong>Cancelled</strong>", cancelled);
        Assert.DoesNotContain("Edit</a>", cancelled);

        // Going back to it leads to the page that only shows it, which says why.
        Assert.Equal($"{page}/details", await RedirectAsync(browser.GetAsync($"{page}?tab=review")));
        string closed = await ReadAsync(browser, $"{page}/details");
        Assert.Contains($"You can no longer change Order {order}", closed);
        Assert.Contains("<h2>Cancelled</h2>", closed);
        Assert.DoesNotContain("Edit or cancel Order", closed);
    }

    [Fact]
    public async Task Should_OfferToDeleteTheDraft_When_ItsLastProductIsRemoved()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Sling blue"));
        using HttpClient api = site.Api(rep);
        await StartAsync(api, location, product);
        int order = Assert.Single(await ReadOrdersAsync(location)).Id;
        using HttpClient browser = site.Browser(rep);
        string hub = $"/rep/locations/{location}";
        string page = $"{hub}/orders/{order}";
        string review = await ReadAsync(browser, $"{page}?tab=review");
        Assert.DoesNotContain("Delete Order</button>", review);
        Assert.Contains($"{page}?tab=review&confirm=true", review);
        Assert.Contains("It has 1 product.", await ReadAsync(browser, $"{page}?tab=review&confirm=true"));

        string empty = await ReadAsync(browser, await RedirectAsync(PostAsync(
            browser, $"{page}?handler=Remove&tab=review&productId={product}", review, ("WasPending", "false"))));
        Assert.Contains($"Delete Order {order}?</h2>", empty);
        Assert.Contains("There are no products on this Order.", empty);
        Assert.Contains("Add products</a>", empty);

        for (int i = 0; i < 2; i++)
            Assert.Equal(hub, await RedirectAsync(PostAsync(browser, $"{page}?handler=Delete&tab=review", empty)));
        Assert.Contains($"Order {order} deleted.", await ReadAsync(browser, hub));
        Assert.Empty(await ReadOrdersAsync(location));
    }

    [Fact]
    public async Task Should_OfferOnlyWhatTheRepCanDo_When_TheLocationIsSomeoneElses()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Crutch grey"));
        using HttpClient api = site.Api(rep);
        await StartAsync(api, location, product);
        await StartAsync(api, location, product);
        int[] orders = [.. (await ReadOrdersAsync(location)).Select(order => order.Id).Order()];
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/orders/{orders[1]}/submission",
            new { lines = new[] { new { productId = product, quantity = 1, unitPrice = 1m } } }));
        StaffSite.Account other = site.CreateAccount(["Field Salesperson"]);
        await site.AssignAsync(location, other.Subject);
        string hub = $"/rep/locations/{location}";

        using HttpClient browser = site.Browser(rep);
        string own = await ReadAsync(browser, hub);
        Assert.Contains($@"aria-label=""Delete Order {orders[0]}""", own);
        Assert.Contains($@"aria-label=""Edit Order {orders[1]}""", own);
        string stranded = await ReadAsync(browser, $"{hub}/orders/{orders[0]}?tab=review");
        Assert.Contains("you can only delete the Order", stranded);
        Assert.Contains("Delete Order</button>", stranded);
        Assert.DoesNotContain("Submit Order", stranded);
        Assert.DoesNotContain("Order Pad", stranded);
        Assert.Contains("</main>", stranded);

        // The new owner sees the submitted order, and cannot change it.
        using HttpClient reader = site.Browser(other);
        string seen = await ReadAsync(reader, hub);
        Assert.Contains($"Order {orders[1]}: <strong>Pending</strong>", seen);
        Assert.DoesNotContain("Edit</a>", seen);
        Assert.DoesNotContain($"Order {orders[0]}:", seen);
        using HttpClient otherApi = site.Api(other);
        string path = $"/api/v1/staff/rep/locations/{location}/orders";
        await AssertStatusAsync(HttpStatusCode.NotFound, otherApi.PostAsync($"{path}/{orders[1]}/cancellation", null));
        await AssertStatusAsync(HttpStatusCode.NotFound, otherApi.DeleteAsync($"{path}/{orders[0]}"));
        await AssertStatusAsync(HttpStatusCode.Conflict, api.DeleteAsync($"{path}/{orders[1]}"));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.DeleteAsync($"{path}/{orders[1]}/lines/{product}?state=Pending"));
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
        Assert.Contains("Quantity: 1", review);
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

    [Fact]
    public async Task Should_PageOrderPadWithCursorsAndPreserveCursorAcrossRedirects()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string prefix = $"PadItem-{Guid.NewGuid():N}"[..16];
        Guid[] products = await site.AddProductsAsync([.. Enumerable.Range(0, 25).Select(i => $"{prefix} {i:D2}")]);
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/orders";

        string first = await ReadAsync(browser, $"{page}?search={prefix}");
        Assert.Contains("Showing 20 products", first);
        Assert.Contains($"{prefix} 00", first);
        Assert.DoesNotContain($"{prefix} 20", first);
        Assert.Contains(">Next page</a>", first);
        Assert.DoesNotContain(">First page</a>", first);

        Match nextLink = Regex.Match(
            first, @"href=""([^""]*cursor=([^""&]+)[^""]*)"">Next page</a>");
        Assert.True(nextLink.Success);
        string nextHref = WebUtility.HtmlDecode(nextLink.Groups[1].Value);
        string nextCursor = WebUtility.HtmlDecode(nextLink.Groups[2].Value);

        string second = await ReadAsync(browser, nextHref);
        Assert.Contains("Showing 5 products", second);
        Assert.Contains($"{prefix} 20", second);
        Assert.Contains($"{prefix} 24", second);
        Assert.DoesNotContain($"{prefix} 00", second);
        Assert.Contains(">First page</a>", second);
        Assert.DoesNotContain(">Next page</a>", second);

        // Opening the quantity popover and saving a line on page 2 preserves the active cursor across PRG redirect.
        string popoverUrl = $"{page}?tab=pad&search={prefix}&cursor={Uri.EscapeDataString(nextCursor)}&productId={products[20]}";
        string popover = await ReadAsync(browser, popoverUrl);
        Assert.Contains($"{prefix} 20</h2>", popover);
        string redirect = await RedirectAsync(PostAsync(
            browser,
            $"{page}?handler=Set&tab=pad&search={prefix}&cursor={Uri.EscapeDataString(nextCursor)}&productId={products[20]}",
            popover,
            ("SubmissionId", Guid.NewGuid().ToString()),
            ("OrderQuantity", "4")));
        Assert.Contains($"cursor={Uri.EscapeDataString(nextCursor)}", redirect);
        Assert.EndsWith($"#product-{products[20]}", redirect);

        string returned = await ReadAsync(browser, redirect);
        Assert.Contains(">On order (4)</a>", returned);
        Assert.Contains($"{prefix} 20", returned);
        Assert.DoesNotContain($"{prefix} 00", returned);

        await AssertStatusAsync(HttpStatusCode.BadRequest, browser.GetAsync($"{page}?search={prefix}&cursor=invalid"));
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

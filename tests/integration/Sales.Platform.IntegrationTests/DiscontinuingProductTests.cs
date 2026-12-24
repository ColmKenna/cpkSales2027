using System.Net;
using System.Net.Http.Json;
using Sales.Api.Features.Catalog;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class DiscontinuingProductTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Notice = "Being discontinued";

    [Fact]
    public async Task Should_FlagTheProductAndKeepItOnSale_When_HeadOfficeMarksItDiscontinuing()
    {
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Guid[] products = await site.AddProductsAsync($"{key}-1", $"{key}-2");
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        using HttpClient customer = site.Api(site.CreateAccount([]));
        string productPage = $"/head-office/products/{products[0]}";
        string orders = $"/rep/locations/{location}/orders", call = $"/rep/locations/{location}/calls/new";
        Assert.DoesNotContain(Notice, await ReadAsync(browser, $"{orders}?search={key}"));

        string page = await MarkAsync(headOffice, productPage, "Discontinuing");
        Assert.Contains("The product is marked as Discontinuing.", page);
        Assert.Contains("<strong>Discontinuing</strong>", page);
        Assert.Contains(@"<option value=""Discontinuing"" selected=""selected"">", page);
        Assert.Contains("<td>Discontinuing</td>", await ReadAsync(headOffice, $"/head-office/products?Search={key}-1"));

        // Only the marked product says so, on the order pad and in the popover, and it can be ordered.
        string pad = await ReadAsync(browser, $"{orders}?search={key}");
        Assert.Equal(1, CountNotices(pad));
        Assert.Contains($"Add to order: {key}-1", pad);
        Assert.Contains($"<strong>{Notice}</strong>", await ReadAsync(browser, $"{orders}?search={key}&productId={products[0]}"));
        Assert.DoesNotContain(Notice, await ReadAsync(browser, $"{orders}?search={key}-2&productId={products[1]}"));
        string order = await RedirectAsync(PostAsync(
            browser, $"{orders}?handler=Set&productId={products[0]}", pad,
            ("SubmissionId", $"{Guid.NewGuid()}"), ("OrderQuantity", "4")));
        string review = await ReadAsync(browser, $"{order.Split('?')[0]}?tab=review");
        Assert.Equal(1, CountNotices(review));
        Assert.Contains("Submit Order</button>", review);

        // A call says so where the product is found, where it is counted and on its draft order.
        string callForm = await ReadAsync(browser, call);
        (string, string)[] recorded =
        [
            ("SubmissionId", $"{Guid.NewGuid()}"), ("Channel", "Phone"),
            ("Stock[0].ProductId", $"{products[0]}"), ("Stock[0].IsLow", "true"),
            ("Order[0].ProductId", $"{products[0]}"), ("Order[0].Quantity", "2")
        ];
        Assert.Equal(3, CountNotices(await PostPageAsync(
            browser, $"{call}?handler=Edit", callForm, [.. recorded, ("ProductSearch", key)])));
        await RedirectAsync(PostAsync(browser, call, callForm, recorded));
        string low = await ReadAsync(browser, $"{orders}?tab=low");
        Assert.Equal(1, CountNotices(low));
        Assert.Contains($"Add to order: {key}-1", low);

        await AssertStatusAsync(HttpStatusCode.Created,
            customer.PostAsJsonAsync("/api/v1/orders", new { catalogItemId = products[0], quantity = 1 }));
        PublicCatalogItem? listed = await customer.GetFromJsonAsync<PublicCatalogItem>($"/api/v1/catalog/items/{products[0]}");
        Assert.Equal(ProductAvailability.Discontinuing, listed!.Availability);

        Assert.DoesNotContain("<strong>Discontinuing</strong>", await MarkAsync(headOffice, productPage, "Active"));
        Assert.DoesNotContain(Notice, await ReadAsync(browser, $"{orders}?search={key}"));
    }

    [Fact]
    public async Task Should_TellCustomers_When_AProductInThePublicCatalogueIsDiscontinuing()
    {
        // Sorts before the sample products, so it is on the first page.
        string name = $"Ending {Guid.NewGuid():N}";
        Guid product = Assert.Single(await site.AddProductsAsync(name));
        using HttpClient anyone = site.Browser();
        using HttpClient customer = site.Browser(site.CreateAccount([]));
        Assert.DoesNotContain(Notice, await ReadAsync(anyone, "/"));

        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        await AssertStatusAsync(HttpStatusCode.OK, MarkAsync(api, product, "Discontinuing"));

        Assert.Contains($"{name} ({Notice})", await ReadAsync(anyone, "/"));
        Assert.Contains($"{name} ({Notice})", await ReadAsync(customer, "/Orders"));
        await AssertStatusAsync(HttpStatusCode.OK, MarkAsync(api, product, "Active"));
    }

    [Fact]
    public async Task Should_RefuseTheMark_When_ItIsNotAChoiceOrTheCallerIsNotHeadOffice()
    {
        Guid product = Assert.Single(await site.AddProductsAsync("Checked"));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient manager = site.Api(site.CreateAccount([StaffRoles.Manager]));
        using HttpClient rep = site.Api(site.CreateAccount([StaffRoles.Rep]));
        string page = $"/head-office/products/{product}";

        foreach (string? choice in new[] { "Unavailable", "RunOut", "Retired", "", null })
            await AssertStatusAsync(HttpStatusCode.BadRequest, MarkAsync(api, product, choice));
        await AssertStatusAsync(HttpStatusCode.BadRequest, PostAsync(
            headOffice, $"{page}?handler=Availability", await ReadAsync(headOffice, page), ("MarkedAs", "Unavailable")));
        await AssertStatusAsync(HttpStatusCode.NotFound, MarkAsync(api, Guid.NewGuid(), "Active"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, MarkAsync(manager, product, "Discontinuing"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, MarkAsync(rep, product, "Discontinuing"));
        Assert.DoesNotContain("<strong>Discontinuing</strong>", await ReadAsync(headOffice, page));
    }

    private static int CountNotices(string html) => html.Split($@"class=""notice"">{Notice}<").Length - 1;

    private static Task<HttpResponseMessage> MarkAsync(HttpClient api, Guid product, string? markedAs) =>
        api.PutAsJsonAsync($"/api/v1/staff/head-office/products/{product}/availability", new { markedAs });

    /// <summary>Marks the product with the form on its page, and returns the page that follows.</summary>
    private static async Task<string> MarkAsync(HttpClient headOffice, string productPage, string markedAs)
    {
        string form = await ReadAsync(headOffice, productPage);
        Assert.Contains($@"action=""{productPage}?handler=Availability""", form);
        Assert.Equal(productPage, await RedirectAsync(
            PostAsync(headOffice, $"{productPage}?handler=Availability", form, ("MarkedAs", markedAs))));
        return await ReadAsync(headOffice, productPage);
    }

    private static async Task<string> RedirectAsync(Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }
}

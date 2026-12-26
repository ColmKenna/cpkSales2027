using System.Net;
using System.Net.Http.Json;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class RetiredProductTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Products = "/api/v1/staff/head-office/products";
    private const string Ranges = "/api/v1/staff/head-office/ranges";

    [Fact]
    public async Task Should_ShowTheImpactThenTakeTheProductOffSaleInEveryRange_When_ItIsRetired()
    {
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Guid product = Assert.Single(await site.AddProductsAsync(key));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        await AssertStatusAsync(HttpStatusCode.Created,
            api.PostAsJsonAsync(Ranges, new { name = $"Core {key}", productIds = new[] { product } }));
        await AssertStatusAsync(HttpStatusCode.Created,
            api.PostAsJsonAsync(Ranges, new { name = $"Summer {key}", productIds = new[] { product } }));
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string productPage = $"/head-office/products/{product}", retire = $"{productPage}/retire";
        string orders = $"/rep/locations/{location}/orders", call = $"/rep/locations/{location}/calls/new";

        // One location stocks it, and one open order has it.
        string form = await ReadAsync(browser, call);
        (string, string)[] counted =
        [
            ("SubmissionId", $"{Guid.NewGuid()}"), ("Channel", "InPerson"), ("Stock[0].ProductId", $"{product}"),
            ("Stock[0].IsLow", "true"), ("Stock[0].Count", "2")
        ];
        await RedirectAsync(PostAsync(browser, call, form, [.. counted, ("confirmed", "true")]));
        string pad = await ReadAsync(browser, $"{orders}?search={key}");
        string order = (await RedirectAsync(PostAsync(
            browser, $"{orders}?handler=Set&productId={product}", pad,
            ("SubmissionId", $"{Guid.NewGuid()}"), ("OrderQuantity", "4")))).Split('?')[0];

        string openedBefore = await ReadAsync(headOffice, productPage);
        Assert.Contains($@"href=""{retire}""", openedBefore);
        string confirm = await ReadAsync(headOffice, retire);
        Assert.Contains("will become Unavailable immediately, even though 2 active Ranges have it.", confirm);
        Assert.Contains("<strong>1 Location stocks it</strong>", confirm);
        Assert.Contains("0 Orders with it Accepted in the last 30 days", confirm);
        Assert.Contains("1 open Order with it, Draft or Pending, will still be processed, but without it", confirm);
        Assert.Contains($"It stays listed in Core {key}, Summer {key}.", confirm);
        Assert.Contains($@"action=""{retire}""", confirm);
        Assert.Contains($"Add to order: {key}", await ReadAsync(browser, $"{orders}?search={key}"));

        Assert.Equal(productPage, await RedirectAsync(PostAsync(headOffice, retire, confirm)));
        string page = await ReadAsync(headOffice, productPage);
        Assert.Contains("The product is retired.", page);
        Assert.Contains("<strong>Unavailable</strong>: retired", page);
        Assert.DoesNotContain($@"href=""{retire}""", page);

        // Reps see why, in every range. The order goes through.
        pad = await ReadAsync(browser, $"{orders}?search={key}");
        Assert.Contains("Unavailable: retired", pad);
        Assert.DoesNotContain($"Add to order: {key}", pad);
        Assert.Contains("Can't add: retired", await ReadAsync(browser, $"{orders}?tab=low"));
        Assert.Contains("Unavailable: retired. You can still count it.",
            await PostPageAsync(browser, $"{call}?handler=Edit", form, [.. counted, ("ProductSearch", key)]));
        string review = await ReadAsync(browser, $"{order}?tab=review");
        Assert.Contains("Unavailable since you added it: retired.", review);
        await RedirectAsync(PostAsync(browser, $"{order}?handler=Submit&tab=review", review,
            ("Reviewed[0].ProductId", $"{product}"), ("Reviewed[0].Quantity", "4"), ("Reviewed[0].UnitPrice", "1.00")));

        // Going back, or saving a page from before, changes nothing.
        Assert.Equal(productPage, await RedirectAsync(headOffice.GetAsync(retire)));
        Assert.Contains("was retired already", await ReadAsync(headOffice, productPage));
        await RedirectAsync(PostAsync(headOffice, retire, confirm));
        Assert.Contains("was retired already", await ReadAsync(headOffice, productPage));
        await RedirectAsync(PostAsync(headOffice, $"{productPage}?handler=Availability", openedBefore,
            ("MarkedAs", "Discontinuing"), ("BringBack", "false")));
        page = await ReadAsync(headOffice, productPage);
        Assert.Contains("Someone else retired this product", page);
        Assert.Contains(@"name=""BringBack"" value=""true""", page);

        await RedirectAsync(PostAsync(headOffice, $"{productPage}?handler=Availability", page,
            ("MarkedAs", "Active"), ("BringBack", "true")));
        Assert.Contains("The product is no longer retired, and is marked as Active.",
            await ReadAsync(headOffice, productPage));
        Assert.Contains($"Add to order: {key}", await ReadAsync(browser, $"{orders}?search={key}"));
    }

    [Fact]
    public async Task Should_LeaveItOutOfTheCatalogueAndRefuseOrders_When_AProductIsRetired()
    {
        // Sorts before the sample products, so it is on the first page.
        string name = $"Aaa {Guid.NewGuid():N}";
        Guid product = Assert.Single(await site.AddProductsAsync(name));
        StaffSite.Account account = site.CreateAccount([]);
        using HttpClient customer = site.Browser(account);
        using HttpClient customerApi = site.Api(account);
        using HttpClient headOffice = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        Assert.Contains(name, await ReadAsync(customer, "/"));

        await AssertStatusAsync(HttpStatusCode.OK, headOffice.PostAsync($"{Products}/{product}/retirement", null));

        Assert.DoesNotContain(name, await ReadAsync(customer, "/"));
        using HttpResponseMessage refused = await customerApi.PostAsJsonAsync(
            "/api/v1/orders", new { catalogItemId = product, quantity = 1 });
        Assert.False(refused.IsSuccessStatusCode);
    }

    [Fact]
    public async Task Should_SayWhichProductsAreRetired_When_TheirRangeIsArchived()
    {
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Guid[] products = await site.AddProductsAsync($"{key}-1", $"{key}-2");
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpResponseMessage created = await api.PostAsJsonAsync(
            Ranges, new { name = $"Summer {key}", productIds = products });
        int range = (await created.Content.ReadFromJsonAsync<CreatedRange>())!.Id;
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsync($"{Products}/{products[1]}/retirement", null));

        string page = await ReadAsync(headOffice, $"/head-office/ranges/{range}/archive");
        Assert.Contains("1 product becomes Unavailable", page);
        Assert.Contains("1 product is retired, and Unavailable already", page);

        // It is its last range, but nothing changes for it, so there is no warning.
        string own = await ReadAsync(headOffice, $"/head-office/products/{products[1]}");
        Assert.Contains("It is retired, so it can't be ordered through any of these.", own);
        await RedirectAsync(PostAsync(
            headOffice, $"/head-office/ranges/{range}/products/{products[1]}/remove?fromProduct=true", own));
        Assert.Contains("adding it to one does not put it back on sale",
            await ReadAsync(headOffice, $"/head-office/products/{products[1]}"));
    }

    [Fact]
    public async Task Should_Refuse_When_TheProductOrTheRoleIsWrong()
    {
        Guid product = Assert.Single(await site.AddProductsAsync("Kept"));
        using HttpClient headOffice = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient manager = site.Api(site.CreateAccount([StaffRoles.Manager]));
        string address = $"{Products}/{product}/retirement", unknown = $"{Products}/{Guid.NewGuid()}/retirement";

        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.GetAsync(address));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.PostAsync(address, null));
        await AssertStatusAsync(HttpStatusCode.NotFound, headOffice.GetAsync(unknown));
        await AssertStatusAsync(HttpStatusCode.NotFound, headOffice.PostAsync(unknown, null));

        await AssertStatusAsync(HttpStatusCode.OK, headOffice.PostAsync(address, null));
        await AssertStatusAsync(HttpStatusCode.Conflict, headOffice.GetAsync(address));
        await AssertStatusAsync(HttpStatusCode.Conflict, headOffice.PostAsync(address, null));
        await AssertStatusAsync(HttpStatusCode.Conflict, headOffice.PutAsJsonAsync(
            $"{Products}/{product}/availability", new { markedAs = "Active" }));
    }

    private sealed record CreatedRange(int Id);

    private static async Task<string> RedirectAsync(Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }
}

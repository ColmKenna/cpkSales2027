using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class TemporarilyUnavailableProductTests(StaffSite site) : IClassFixture<StaffSite>
{
    private static readonly DateOnly Today = new BusinessCalendar(TimeProvider.System).Today;

    [Fact]
    public async Task Should_StopNewOrdersButNotStockChecks_When_AProductIsTemporarilyUnavailable()
    {
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Guid product = Assert.Single(await site.AddProductsAsync(key));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string productPage = $"/head-office/products/{product}";
        string orders = $"/rep/locations/{location}/orders", call = $"/rep/locations/{location}/calls/new";

        // One order has the product already.
        string pad = await ReadAsync(browser, $"{orders}?search={key}");
        string order = (await RedirectAsync(PostAsync(
            browser, $"{orders}?handler=Set&productId={product}", pad,
            ("SubmissionId", $"{Guid.NewGuid()}"), ("OrderQuantity", "4")))).Split('?')[0];

        DateOnly first = Today.AddDays(20), later = Today.AddDays(40);
        string page = await SaveAsync(headOffice, productPage, "TemporarilyUnavailable", first);
        Assert.Contains("The product is marked as Temporarily Unavailable.", page);
        Assert.Contains($"Reps and customers see \"{Back(first)}\"", page);
        Assert.Contains($@"value=""{Iso(first)}""", page);
        Assert.Contains(@"<option value=""TemporarilyUnavailable"" selected=""selected"">", page);
        Assert.Contains("<td>Temporarily Unavailable</td>", await ReadAsync(headOffice, $"/head-office/products?Search={key}"));

        pad = await ReadAsync(browser, $"{orders}?search={key}");
        Assert.Contains($@"class=""notice"">{Back(first)}<", pad);
        Assert.DoesNotContain($"Add to order: {key}", pad);
        Assert.DoesNotContain("OrderQuantity", await ReadAsync(browser, $"{orders}?search={key}&productId={product}"));

        // The order goes through, but cannot have more of it.
        string review = await ReadAsync(browser, $"{order}?tab=review");
        Assert.Contains($"Temporarily Unavailable since you added it: b{Back(first)[1..]}. It stays on the Order", review);
        string raised = await PostPageAsync(browser, $"{order}?handler=Set&tab=review&productId={product}", review,
            ("OrderQuantity", "5"));
        Assert.Contains($"{key} is Temporarily Unavailable: b{Back(first)[1..]}. You can lower its quantity", raised);
        await RedirectAsync(PostAsync(browser, $"{order}?handler=Submit&tab=review", review,
            ("Reviewed[0].ProductId", $"{product}"), ("Reviewed[0].Quantity", "4"), ("Reviewed[0].UnitPrice", "1.00")));

        // It can be counted, but not put on the call's draft order.
        string form = await ReadAsync(browser, call);
        (string, string)[] counted =
        [
            ("SubmissionId", $"{Guid.NewGuid()}"), ("Channel", "InPerson"), ("Stock[0].ProductId", $"{product}"),
            ("Stock[0].IsLow", "true"), ("Stock[0].Count", "2")
        ];
        string found = await PostPageAsync(browser, $"{call}?handler=Edit", form, [.. counted, ("ProductSearch", key)]);
        Assert.Contains($"{Back(first)}. You can still count it.", found);
        Assert.DoesNotContain($"Add to order: {key}", found);
        await RedirectAsync(PostAsync(browser, call, form, [.. counted, ("confirmed", "true")]));
        Assert.Contains($"Can't add: b{Back(first)[1..]}", await ReadAsync(browser, $"{orders}?tab=low"));

        await SaveAsync(headOffice, productPage, "TemporarilyUnavailable", later);
        Assert.Contains(Back(later), await ReadAsync(browser, $"{orders}?search={key}"));
        await SaveAsync(headOffice, productPage, "TemporarilyUnavailable", null);
        Assert.Contains("Temporarily out of stock", await ReadAsync(browser, $"{orders}?search={key}"));
        await SaveAsync(headOffice, productPage, "Active", later);
        pad = await ReadAsync(browser, $"{orders}?search={key}");
        Assert.Contains($"Add to order: {key}", pad);
        Assert.DoesNotContain("tock around", pad);
    }

    [Fact]
    public async Task Should_TellCustomersAndRefuseTheirOrders_When_AProductIsTemporarilyUnavailable()
    {
        // Sorts before the sample products, so it is on the first page.
        string name = $"Away {Guid.NewGuid():N}";
        Guid product = Assert.Single(await site.AddProductsAsync(name));
        StaffSite.Account account = site.CreateAccount([]);
        using HttpClient customer = site.Browser(account);
        using HttpClient customerApi = site.Api(account);
        using HttpClient headOffice = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        string openedBefore = await ReadAsync(customer, "/Orders");
        DateOnly day = Today.AddDays(20);
        await AssertStatusAsync(HttpStatusCode.OK, MarkAsync(headOffice, product, Iso(day)));

        Assert.Contains($"{name} ({Back(day)})", await ReadAsync(customer, "/"));
        Assert.Matches($@"<option value=""{product}"" disabled=""disabled"">[^<]*{Back(day)}", await ReadAsync(customer, "/Orders"));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            customerApi.PostAsJsonAsync("/api/v1/orders", new { catalogItemId = product, quantity = 1 }));
        Assert.Contains($"{name} ({Back(day)}) can't be ordered now. Choose another item.", await PostPageAsync(
            customer, "/Orders", openedBefore, ("SelectedCatalogItemId", $"{product}"), ("Quantity", "1")));
    }

    [Fact]
    public async Task Should_ExplainAndSaveNothing_When_TheDayIsWrong()
    {
        Guid product = Assert.Single(await site.AddProductsAsync("Dated"));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        string productPage = $"/head-office/products/{product}";
        string form = await ReadAsync(headOffice, productPage);

        foreach (string wrong in new[] { Iso(Today), Iso(Today.AddYears(1)), "soon" })
        {
            string refused = await PostPageAsync(headOffice, $"{productPage}?handler=Availability", form,
                ("MarkedAs", "TemporarilyUnavailable"), ("ExpectedBack", wrong));
            Assert.Contains("Choose a day after today and less than a year away, or leave this empty.", refused);
            Assert.Contains(@"<option value=""TemporarilyUnavailable"" selected=""selected"">", refused);
            await AssertStatusAsync(HttpStatusCode.BadRequest, MarkAsync(api, product, wrong));
        }

        Assert.Contains(@"<option value=""Active"" selected=""selected"">", await ReadAsync(headOffice, productPage));
        await AssertStatusAsync(HttpStatusCode.OK, MarkAsync(api, product, Iso(Today.AddYears(1).AddDays(-1))));
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Back(DateOnly day) =>
        $"Back in stock around {day.ToString("d MMMM", CultureInfo.InvariantCulture)}";

    private static Task<HttpResponseMessage> MarkAsync(HttpClient api, Guid product, string expectedBack) =>
        api.PutAsJsonAsync(
            $"/api/v1/staff/head-office/products/{product}/availability",
            new { markedAs = "TemporarilyUnavailable", expectedBack });

    /// <summary>Marks the product with the form on its page, and returns the page that follows.</summary>
    private static async Task<string> SaveAsync(
        HttpClient headOffice, string productPage, string markedAs, DateOnly? expectedBack)
    {
        string form = await ReadAsync(headOffice, productPage);
        Assert.Equal(productPage, await RedirectAsync(PostAsync(headOffice, $"{productPage}?handler=Availability", form,
            ("MarkedAs", markedAs), ("ExpectedBack", expectedBack is { } day ? Iso(day) : ""))));
        return await ReadAsync(headOffice, productPage);
    }

    private static async Task<string> RedirectAsync(Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }
}

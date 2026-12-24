using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Features.Catalog;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class RunOutProductTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Notice = "Limited stock, no restock — not guaranteed until confirmed by head office";

    [Fact]
    public async Task Should_ShowWhatIsLeftUntilNothingIs_When_RepsOrderAProductInRunOut()
    {
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Guid product = Assert.Single(await site.AddProductsAsync(key));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient browser = site.Browser(rep);
        string productPage = $"/head-office/products/{product}", orders = $"/rep/locations/{location}/orders";

        string page = await SetRunOutAsync(headOffice, productPage, "340");
        Assert.Contains("The product is marked as Run-out.", page);
        Assert.Contains("<strong>Remaining: 340</strong> of 340", page);
        Assert.Contains(@"<option value=""RunOut"" selected=""selected"">", page);
        Assert.Contains("<td>Run-out</td>", await ReadAsync(headOffice, $"/head-office/products?Search={key}"));

        string pad = await ReadAsync(browser, $"{orders}?search={key}");
        Assert.Contains($@"class=""notice"">{Notice}. About 340 left<", pad);
        string order = (await RedirectAsync(PostAsync(
            browser, $"{orders}?handler=Set&productId={product}", pad,
            ("SubmissionId", $"{Guid.NewGuid()}"), ("OrderQuantity", "350")))).Split('?')[0];
        string review = await ReadAsync(browser, $"{order}?tab=review");
        Assert.Contains($"{Notice}. About 340 left", review);

        await RedirectAsync(PostAsync(browser, $"{order}?handler=Submit&tab=review", review,
            ("Reviewed[0].ProductId", $"{product}"), ("Reviewed[0].Quantity", "350"), ("Reviewed[0].UnitPrice", "1.00")));

        page = await ReadAsync(headOffice, productPage);
        Assert.Contains("<strong>Unavailable</strong>: the Run-out Quantity is used up", page);
        Assert.Contains("<strong>Remaining: 0</strong> of 340", page);
        Assert.Contains("Oversold by 10.", page);
        pad = await ReadAsync(browser, $"{orders}?search={key}");
        Assert.Contains("Unavailable: none left to order, and no restock", pad);
        Assert.DoesNotContain($"Add to order: {key}", pad);

        // Head Office found more, which keeps what was ordered.
        page = await SetRunOutAsync(headOffice, productPage, "400");
        Assert.Contains("<strong>Remaining: 50</strong> of 400", page);
        Assert.Contains($"{Notice}. About 50 left", await ReadAsync(browser, $"{orders}?search={key}"));
    }

    [Fact]
    public async Task Should_TellCustomersAndCountTheirOrders_When_AProductIsInRunOut()
    {
        // Sorts before the sample products, so it is on the first page.
        string name = $"Ending {Guid.NewGuid():N}";
        Guid product = Assert.Single(await site.AddProductsAsync(name));
        using HttpClient anyone = site.Browser();
        using HttpClient customer = site.Api(site.CreateAccount([]));
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        await AssertStatusAsync(HttpStatusCode.OK, MarkAsync(api, product, 3m));
        Assert.Contains($"{name} ({Notice}. About 3 left)", await ReadAsync(anyone, "/"));

        await AssertStatusAsync(HttpStatusCode.Created,
            customer.PostAsJsonAsync("/api/v1/orders", new { catalogItemId = product, quantity = 3 }));

        Assert.DoesNotContain(name, await ReadAsync(anyone, "/"));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            customer.PostAsJsonAsync("/api/v1/orders", new { catalogItemId = product, quantity = 1 }));
    }

    [Fact]
    public async Task Should_ExplainAndSaveNothing_When_TheQuantityOrTheUnitIsWrong()
    {
        Guid product = Assert.Single(await site.AddProductsAsync("Weighed"));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        string productPage = $"/head-office/products/{product}", action = $"{productPage}?handler=Availability";
        string form = await ReadAsync(headOffice, productPage);

        foreach (string wrong in new[] { "", "0", "-1", "2.5", "many", "10000000" })
        {
            string refused = await PostPageAsync(headOffice, action, form,
                ("MarkedAs", "RunOut"), ("RunOutUnit", "Each"), ("RunOutQuantity", wrong));
            Assert.Contains("Enter a whole number from 1 to 9999999.", refused);
            Assert.Contains(@"<option value=""RunOut"" selected=""selected"">", refused);
        }

        foreach (decimal? wrong in new decimal?[] { null, 0m, 1.5m, 10_000_000m })
            await AssertStatusAsync(HttpStatusCode.BadRequest, MarkAsync(api, product, wrong));

        // Someone changes the unit while the form is open.
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ProductStore>()
                .SetMeasureAsync(product, new ProductMeasure(UnitOfMeasure.Kilogram, 1m, 0.5m));
        Assert.Contains("Someone else changed the unit", await PostPageAsync(headOffice, action, form,
            ("MarkedAs", "RunOut"), ("RunOutUnit", "Each"), ("RunOutQuantity", "12")));
        Assert.DoesNotContain("<strong>Run-out</strong>", await ReadAsync(headOffice, productPage));

        string page = await SetRunOutAsync(headOffice, productPage, "12.5", "Kilogram");
        Assert.Contains("<strong>Remaining: 12.5 kg</strong> of 12.5 kg", page);
        Assert.Contains("This product is in Run-out", await PostPageAsync(
            headOffice, $"{productPage}?handler=Measure", page, ("Measure.Unit", "Each")));
    }

    private static Task<HttpResponseMessage> MarkAsync(HttpClient api, Guid product, decimal? runOutQuantity) =>
        api.PutAsJsonAsync(
            $"/api/v1/staff/head-office/products/{product}/availability",
            new { markedAs = "RunOut", runOutQuantity, unit = "Each" });

    /// <summary>Puts the product in run-out with the form on its page, and returns the page that follows.</summary>
    private static async Task<string> SetRunOutAsync(
        HttpClient headOffice, string productPage, string quantity, string unit = "Each")
    {
        string form = await ReadAsync(headOffice, productPage);
        Assert.Contains($@"name=""RunOutUnit"" value=""{unit}""", form);
        Assert.Equal(productPage, await RedirectAsync(PostAsync(headOffice, $"{productPage}?handler=Availability", form,
            ("MarkedAs", "RunOut"), ("RunOutUnit", unit), ("RunOutQuantity", quantity))));
        return await ReadAsync(headOffice, productPage);
    }

    private static async Task<string> RedirectAsync(Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }
}

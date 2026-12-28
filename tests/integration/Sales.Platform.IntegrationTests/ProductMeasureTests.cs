using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed partial class ProductMeasureTests(StaffSite site) : IClassFixture<StaffSite>
{
    [GeneratedRegex(@"href=""([^""]*products/new[^""]*)""")]
    private static partial Regex NewProductLinkPattern();

    private static readonly ProductMeasure HalfKilograms = new(UnitOfMeasure.Kilogram, 1m, 0.5m);

    [Fact]
    public async Task Should_SellInSteps_When_HeadOfficeChoosesAUnit()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Loose tea"));
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = $"/head-office/products/{product}";
        string form = await ReadAsync(office, page);
        Assert.Contains("can order this product in whole numbers", form);

        string refused = await PostPageAsync(office, $"{page}?handler=Measure", form,
            ("Measure.Unit", "Kilogram"), ("Measure.Minimum", "0"), ("Measure.Step", "half"));
        Assert.Contains("Enter the least that can be ordered, above zero", refused);
        Assert.Contains("Enter how much each step adds, above zero", refused);
        Assert.Matches(@"name=""Measure\.Step"" value=""half""", refused);
        Assert.DoesNotContain(@">Enter a base price", refused);
        Assert.Contains("Choose how the product is sold.", await PostPageAsync(
            office, $"{page}?handler=Measure", form,
            ("Measure.Unit", "Stone"), ("Measure.Minimum", "1"), ("Measure.Step", "1")));

        using (HttpResponseMessage saved = await PostAsync(office, $"{page}?handler=Measure", form,
                   ("Measure.Unit", "Kilogram"), ("Measure.Minimum", "1.0"), ("Measure.Step", "0.5")))
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        string changed = await ReadAsync(office, page);
        Assert.Contains($"The product is sold from 1 kg, in steps of 0.5 kg. Its base price is {1m:C} per kg.", changed);
        Assert.Matches(@"name=""Measure\.Step"" value=""0\.5""", changed);

        // The rep's popover takes 1 kg and then half kilograms.
        using HttpClient browser = site.Browser(rep);
        string orders = $"/rep/locations/{location}/orders";
        string popover = await ReadAsync(browser, $"{orders}?search=loose&productId={product}");
        Assert.Contains($"{1m:C} per kg — base price", popover);
        Assert.Contains("Quantity (kg)</label>", popover);
        Assert.Contains("Sold from 1 kg, in steps of 0.5 kg", popover);
        Assert.Contains(@"inputmode=""decimal""", popover);
        string set = $"{orders}?handler=Set&search=loose&productId={product}";
        (string, string) id = ("SubmissionId", Guid.NewGuid().ToString());
        foreach ((string typed, string problem) in new[]
                 {
                     ("0.5", "Enter 1 kg or more"),
                     ("1.7", "This is sold in steps of 0.5 kg. Enter 1.5 or 2"),
                     ("some", "Enter a number, such as 2.5"),
                     ("100000", "Enter 99999 or less")
                 })
            Assert.Contains(problem, await PostPageAsync(
                browser, set, popover, id, ("OrderQuantity", typed), ("OrderUnit", "Kilogram")));
        Assert.Empty(await ReadOrdersAsync(location));

        using (HttpResponseMessage added = await PostAsync(
                   browser, set, popover, id, ("OrderQuantity", "2.5"), ("OrderUnit", "Kilogram")))
            Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        int order = Assert.Single(await ReadOrdersAsync(location)).Id;
        string review = await ReadAsync(browser, $"{orders}/{order}?tab=review");
        Assert.Contains($"2.5 kg at {1m:C} per kg — base price: <strong>{2.5m:C}</strong>", review);
        using (HttpResponseMessage submitted = await PostAsync(
                   browser, $"{orders}/{order}?handler=Submit&tab=review", review, Reviewed(product, "2.5")))
            Assert.Equal($"/rep/locations/{location}", submitted.Headers.Location?.OriginalString);

        // The submitted order keeps its unit when the product goes back to Each.
        using (HttpResponseMessage back = await PostAsync(
                   office, $"{page}?handler=Measure", changed, ("Measure.Unit", "Each")))
            Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.Contains("The product is sold as Each, in whole numbers.", await ReadAsync(office, page));
        LocationOrderLine line = Assert.Single(Assert.Single(await ReadOrdersAsync(location)).Lines);
        Assert.Equal((2.5m, UnitOfMeasure.Kilogram, 1m), (line.Quantity, line.Unit, line.UnitPrice));
        Assert.Contains($"2.5 kg at {1m:C} per kg", await ReadAsync(browser, $"{orders}/{order}/details"));
        Assert.Contains($"2.5 kg at {1m:C} per kg", await ReadAsync(office, $"/head-office/orders/{order}"));
    }

    [Fact]
    public async Task Should_AskTheRepForANewQuantity_When_ADraftProductIsSoldDifferently()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Epsom salts"));
        using HttpClient api = site.Api(rep);
        string orders = $"/api/v1/staff/rep/locations/{location}/orders";
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            orders, new { submissionId = Guid.NewGuid(), productId = product, quantity = 3 }));
        int order = Assert.Single(await ReadOrdersAsync(location)).Id;
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/orders/{order}";
        string stale = await ReadAsync(browser, $"{page}?tab=review&productId={product}");
        await SetMeasureAsync(product, HalfKilograms);

        string review = await ReadAsync(browser, $"{page}?tab=review");
        Assert.Contains("Now sold from 1 kg, in steps of 0.5 kg.", review);
        Assert.DoesNotContain("Submit Order</button>", review);
        Assert.DoesNotMatch(@"name=""OrderQuantity""[^>]*value=""3""",
            await ReadAsync(browser, $"{page}?tab=review&productId={product}"));

        // A page opened earlier cannot turn 4 items into 4 kg, nor submit the 3.
        Assert.Contains("how it is sold changed after this page opened", await PostPageAsync(
            browser, $"{page}?handler=Set&tab=review&productId={product}", stale,
            ("OrderQuantity", "4"), ("OrderUnit", "Each")));
        Assert.Contains("The Order was not submitted", await PostPageAsync(
            browser, $"{page}?handler=Submit&tab=review", stale, Reviewed(product, "3")));
        await AssertStatusAsync(HttpStatusCode.PreconditionFailed, api.PutAsJsonAsync(
            $"{orders}/{order}/lines/{product}", new { quantity = 4 }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync(
            $"{orders}/{order}/lines/{product}", new { quantity = 1.2m, unit = "Kilogram" }));
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync(
            $"{orders}/{order}/lines/{product}", new { quantity = 1.5m, unit = "Kilogram" }));
        Assert.Contains("Submit Order</button>", await ReadAsync(browser, $"{page}?tab=review"));
    }

    [Fact]
    public async Task Should_CountAndOrderInTheUnit_When_ACallIsRecorded()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Bulk cotton"));
        await SetMeasureAsync(product, HalfKilograms);
        using HttpClient browser = site.Browser(rep);
        string page = $"/rep/locations/{location}/calls/new";
        string html = await ReadAsync(browser, page);
        (string, string)[] call =
        [
            ("SubmissionId", Guid.NewGuid().ToString()), ("Channel", "InPerson"),
            ("Stock[0].ProductId", product.ToString()), ("Stock[0].Count", "0.75"), ("Stock[0].IsLow", "true"),
            ("Stock[0].Unit", "Kilogram")
        ];

        html = await PostPageAsync(browser, $"{page}?handler=Order&productId={product}", html, call);
        Assert.Contains("Sold from 1 kg, in steps of 0.5 kg", html);
        Assert.Contains("Stock: <strong>0.75 kg, Low</strong>", html);
        string set = $"{page}?handler=SetOrder&productId={product}";
        Assert.Contains("Enter 1 or 1.5", await PostPageAsync(
            browser, set, html, [.. call, ("OrderQuantity", "1.2"), ("OrderUnit", "Kilogram")]));
        Assert.Contains("How this product is sold has just changed", await PostPageAsync(
            browser, set, html, [.. call, ("OrderQuantity", "1"), ("OrderUnit", "Each")]));
        html = await PostPageAsync(browser, set, html, [.. call, ("OrderQuantity", "1.5"), ("OrderUnit", "Kilogram")]);
        Assert.Contains(">On order (1.5 kg)</button>", html);

        (string, string)[] order =
        [
            ("Order[0].ProductId", product.ToString()), ("Order[0].Quantity", "1.5"), ("Order[0].Unit", "Kilogram")
        ];
        string summary = await PostPageAsync(browser, page, html, [.. call, .. order]);
        Assert.Contains("0.75 kg, Low", summary);
        using (HttpResponseMessage saved = await PostAsync(
                   browser, page, summary, [.. call, .. order, ("confirmed", "true")]))
            Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);

        LocationOrderLine line = Assert.Single(Assert.Single(await ReadOrdersAsync(location)).Lines);
        Assert.Equal((1.5m, UnitOfMeasure.Kilogram), (line.Quantity, line.Unit));
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        Call stored = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Calls.AsNoTracking()
            .Include(c => c.StockLines).SingleAsync(c => c.LocationId == location);
        CallStockLine counted = Assert.Single(stored.StockLines);
        Assert.Equal((0.75m, UnitOfMeasure.Kilogram), (counted.Count, counted.Unit));

        // The saved count keeps its unit, also when it is corrected after the product changed.
        await SetMeasureAsync(product, ProductMeasure.Each);
        Assert.Contains("0.75 kg, Low", await ReadAsync(browser, $"/rep/locations/{location}/calls/{stored.Id}"));
        Assert.Matches(@"Count \(kg\)</label>\s*<input[^>]*inputmode=""decimal""[^>]*value=""0\.75""",
            await ReadAsync(browser, $"/rep/locations/{location}/calls/{stored.Id}/edit"));
    }

    [Fact]
    public async Task Should_AddAProductWithItsUnit_When_HeadOfficeFillsTheForm()
    {
        int category;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            category = (await scope.ServiceProvider.GetRequiredService<CategoryStore>()
                .AddAsync($"Measures {Guid.NewGuid():N}", null)).Category!.Id;
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string categoryPage = await ReadAsync(office, $"/head-office/categories/{category}");
        string path = NewProductLinkPattern().Match(categoryPage).Groups[1].Value;
        Assert.NotEmpty(path);
        string form = await ReadAsync(office, path);
        (string, string)[] fields =
        [
            ("Code", "RIB-10"), ("Name", "Ribbon"), ("BasePrice", "0.45"), ("__Invariant", "BasePrice"),
            ("Measure.Unit", "Metre"), ("Measure.Minimum", "5")
        ];

        Assert.Contains("Enter how much each step adds", await PostPageAsync(office, path, form, fields));
        using HttpResponseMessage added = await PostAsync(office, path, form, [.. fields, ("Measure.Step", "0.25")]);

        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        Assert.Contains($"{0.45m:C} per metre", await ReadAsync(office, $"/head-office/categories/{category}"));
        await using AsyncServiceScope check = site.ApiServices.CreateAsyncScope();
        CatalogItem item = await check.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems
            .AsNoTracking().SingleAsync(i => i.Sku == "RIB-10");
        Assert.Equal((UnitOfMeasure.Metre, 5m, 0.25m), (item.Unit, item.MinimumQuantity, item.QuantityStep));
    }

    [Fact]
    public async Task Should_FollowTheSteps_When_ACustomerOrders()
    {
        Guid product = Assert.Single(await site.AddProductsAsync("Aqueous cream"));
        await SetMeasureAsync(product, HalfKilograms);
        StaffSite.Account customer = site.CreateAccount([]);
        using HttpClient api = site.Api(customer);
        foreach (decimal quantity in new[] { 0.5m, 1.2m, 1000.5m })
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(
                "/api/v1/orders", new { catalogItemId = product, quantity }));
        using HttpClient browser = site.Browser(customer);
        string page = await ReadAsync(browser, "/Orders");
        Assert.Contains($"Aqueous cream ({1m:C} per kg, from 1 kg, in steps of 0.5 kg)", page);
        Assert.Matches(@"name=""Quantity""[^>]*value=""1""", page);
        (string, string) choice = ("SelectedCatalogItemId", product.ToString());

        string refused = await PostPageAsync(
            browser, "/Orders", page, choice, ("Quantity", "1.2"), ("__Invariant", "Quantity"));
        Assert.Contains("This is sold in steps of 0.5 kg. Enter 1 or 1.5.", refused);
        using HttpResponseMessage placed = await PostAsync(
            browser, "/Orders", page, choice, ("Quantity", "1.5"), ("__Invariant", "Quantity"));

        Assert.Equal(HttpStatusCode.Redirect, placed.StatusCode);
        Assert.Contains(">1.5 kg</td>", await ReadAsync(browser, "/Orders"));
        JsonElement order = Assert.Single((await api.GetFromJsonAsync<JsonElement>("/api/v1/orders")).EnumerateArray());
        Assert.Equal((1.5m, 1.5m, "Kilogram"), (order.GetProperty("quantity").GetDecimal(),
            order.GetProperty("totalPrice").GetDecimal(), order.GetProperty("unit").GetString()));
    }

    [Fact]
    public async Task Should_RefuseTheMeasure_When_TheCallerOrTheValuesAreInvalid()
    {
        Guid product = Assert.Single(await site.AddProductsAsync("Guarded salve"));
        string path = $"/api/v1/staff/head-office/products/{product}/measure";
        object valid = new { unit = "Kilogram", minimum = 1m, step = 0.5m };
        using HttpClient anonymous = site.Api();
        await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.PutAsJsonAsync(path, valid));
        using HttpClient rep = site.Api(site.CreateAccount(["Field Salesperson", "Sales Manager"]));
        await AssertStatusAsync(HttpStatusCode.Forbidden, rep.PutAsJsonAsync(path, valid));
        using HttpClient office = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        foreach (object wrong in new object[]
                 {
                     new { unit = "Stone", minimum = 1m, step = 1m }, new { unit = "Kilogram", minimum = 1m },
                     new { unit = "Kilogram", minimum = 1m, step = 0m }, new { unit = "Litre", minimum = 0.0001m, step = 1m }
                 })
            await AssertStatusAsync(HttpStatusCode.BadRequest, office.PutAsJsonAsync(path, wrong));
        await AssertStatusAsync(HttpStatusCode.NotFound, office.PutAsJsonAsync(
            $"/api/v1/staff/head-office/products/{Guid.NewGuid()}/measure", valid));
        await AssertStatusAsync(HttpStatusCode.OK, office.PutAsJsonAsync(path, valid));
    }

    private static (string, string)[] Reviewed(Guid product, string quantity) =>
    [
        ("Reviewed[0].ProductId", product.ToString()), ("Reviewed[0].Quantity", quantity),
        ("Reviewed[0].UnitPrice", "1.00")
    ];

    private async Task SetMeasureAsync(Guid product, ProductMeasure measure)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        Assert.Equal(SetMeasureStatus.Set,
            (await scope.ServiceProvider.GetRequiredService<ProductStore>().SetMeasureAsync(product, measure)).Status);
    }

    private async Task<List<LocationOrder>> ReadOrdersAsync(int location)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationOrders.AsNoTracking()
            .Include(order => order.Lines).Where(order => order.LocationId == location).ToListAsync();
    }
}

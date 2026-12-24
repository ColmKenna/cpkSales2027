using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class SavedRecordTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_ShowTheCallAndItsOrder_When_TheRepOpensThem()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid[] products = await site.AddProductsAsync("Saved gauze", "Saved tape");
        (int call, int order) = await RecordAsync(rep, location, "InPerson", products);
        string hub = $"/rep/locations/{location}";
        string callPage = $"{hub}/calls/{call}";
        string orderPage = $"{hub}/orders/{order}/details";
        using HttpClient browser = site.Browser(rep);

        // A draft opens where it can be changed, not here.
        foreach (string list in new[] { "/rep/home", hub, callPage })
        {
            string html = await ReadAsync(browser, list);
            Assert.Contains($@"aria-label=""Continue Order {order}""", html);
            Assert.DoesNotContain(orderPage, html);
        }

        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync(orderPage));

        await SubmitAsync(rep, location, order, products[0]);
        foreach (string list in new[] { "/rep/home", hub })
        {
            string html = await ReadAsync(browser, list);
            Assert.Contains($@"href=""{callPage}""", html);
            Assert.Contains($@"href=""{orderPage}""", html);
        }

        string saved = await ReadAsync(browser, callPage);
        Assert.Contains("<h1>In-person Call</h1>", saved);
        Assert.Contains("by you", saved);
        Assert.Contains("Showed the <b>spring</b> range\nCall back", saved);
        Assert.Contains("<h2>Stock Check</h2>", saved);
        Assert.Matches(@"(?s)Saved gauze</strong> SAVED GAUZE</div>\s*<strong>2, Low</strong>.*Saved tape.*<strong>Not checked</strong>", saved);
        Assert.Contains($"Order {order}: <strong>Pending</strong>", saved);
        Assert.Contains($@"href=""{orderPage}""", saved);

        string pending = await ReadAsync(browser, orderPage);
        Assert.Contains("<h2>Pending</h2>", pending);
        Assert.Contains("Edit or cancel Order", pending);
        Assert.Contains($@"href=""{callPage}"">In-person Call</a>", pending);
        Assert.Matches(@"3 at .1\.00 each: <strong>.3\.00</strong>", pending);
        Assert.Matches(@"Total without tax: <strong>.3\.00</strong>", pending);

        // The state is read afresh each time.
        await AcceptAsync(order);
        string accepted = await ReadAsync(browser, orderPage);
        Assert.Contains("<h2>Accepted</h2>", accepted);
        Assert.DoesNotContain("Edit or cancel Order", accepted);
    }

    [Fact]
    public async Task Should_ReadTheSame_When_TheProductsCategoryIsRenamedOrChanged()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Filed sunscreen"));
        (int call, int order) = await RecordAsync(rep, location, "InPerson", product);
        await SubmitAsync(rep, location, order, product);
        using HttpClient browser = site.Browser(rep);
        string[] pages = [$"/rep/locations/{location}/calls/{call}", $"/rep/locations/{location}/orders/{order}/details"];
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        CategoryStore categories = scope.ServiceProvider.GetRequiredService<CategoryStore>();
        int suncare = (await categories.AddAsync("Filed suncare", null)).Category!.Id;
        int sprays = (await categories.AddAsync("Filed sprays", suncare)).Category!.Id;
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems
            .Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item.SetProperty(i => i.CategoryId, suncare));
        string[] before = await ReadMainAsync();

        Assert.Equal(RenameCategoryStatus.Renamed, (await categories.RenameAsync(suncare, "Filed sun protection")).Status);
        Assert.Equal(1, (await categories.MoveProductsAsync(suncare, sprays, [product]))!.Count);

        Assert.Equal(before, await ReadMainAsync());

        async Task<string[]> ReadMainAsync()
        {
            List<string> contents = [];
            foreach (string page in pages)
            {
                string html = await ReadAsync(browser, page);
                contents.Add(html[html.IndexOf("<h1>", StringComparison.Ordinal)..html.IndexOf("</main>", StringComparison.Ordinal)]);
            }

            return [.. contents];
        }
    }

    [Fact]
    public async Task Should_ShowThemWithoutChanges_When_TheLocationIsAnotherRepsNow()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Passed on balm"));
        (int call, int order) = await RecordAsync(rep, location, "Phone", product);
        await SubmitAsync(rep, location, order, product);
        await site.RestrictAsync(product);
        StaffSite.Account other = site.CreateAccount(["Field Salesperson"]);
        string callPage = $"/rep/locations/{location}/calls/{call}";
        string orderPage = $"/rep/locations/{location}/orders/{order}/details";
        using HttpClient reader = site.Browser(other);
        await AssertStatusAsync(HttpStatusCode.NotFound, reader.GetAsync(callPage));
        await AssertStatusAsync(HttpStatusCode.NotFound, reader.GetAsync(orderPage));

        await site.AssignAsync(location, other.Subject);

        string seen = await ReadAsync(reader, callPage);
        Assert.Contains("<h2>Stock mentioned</h2>", seen);
        Assert.Contains("by Rep", seen);
        Assert.Contains("Not available to you", seen);
        Assert.DoesNotContain("Passed on balm", seen);
        Assert.DoesNotContain("Edit</a>", seen);
        string order2 = await ReadAsync(reader, orderPage);
        Assert.Contains("by Rep", order2);
        Assert.Contains("Not available to you", order2);
        Assert.DoesNotContain("Passed on balm", order2);
        Assert.DoesNotContain("Edit or cancel Order", order2);

        // The rep who recorded them keeps them, and can still change their pending order.
        using HttpClient browser = site.Browser(rep);
        Assert.Contains("by you", await ReadAsync(browser, callPage));
        Assert.Contains("Edit or cancel Order", await ReadAsync(browser, orderPage));
    }

    [Fact]
    public async Task Should_RefuseSavedRecords_When_TheCallerIsNotARep()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Private salve"));
        (int call, int order) = await RecordAsync(rep, location, "Phone", product);
        using HttpClient anonymous = site.Api();
        using HttpClient manager = site.Api(site.CreateAccount(["Sales Manager", "Head Office User"]));
        foreach (string path in new[] { $"calls/{call}", $"orders/{order}/details" })
        {
            string endpoint = $"/api/v1/staff/rep/locations/{location}/{path}";
            await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.GetAsync(endpoint));
            await AssertStatusAsync(HttpStatusCode.Forbidden, manager.GetAsync(endpoint));
        }
    }

    /// <summary>Saves a call on which the first product is low and goes on a draft. Others are not checked.</summary>
    private async Task<(int Call, int Order)> RecordAsync(
        StaffSite.Account rep, int location, string channel, params Guid[] products)
    {
        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/calls",
            new
            {
                submissionId = Guid.NewGuid(),
                channel,
                pitchNotes = "Showed the <b>spring</b> range\nCall back",
                stock = products.Select((product, i) => new
                {
                    productId = product, count = i == 0 ? 2 : (int?)null, isLow = i == 0
                }),
                order = new[] { new { productId = products[0], quantity = 3 } }
            }));

        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        LocationOrder order = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>()
            .LocationOrders.AsNoTracking().SingleAsync(o => o.LocationId == location);
        return (order.CallId!.Value, order.Id);
    }

    private async Task SubmitAsync(StaffSite.Account rep, int location, int order, Guid product)
    {
        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/orders/{order}/submission",
            new { lines = new[] { new { productId = product, quantity = 3, unitPrice = 1m } } }));
    }

    // The cut-off that accepts orders has its own tests.
    private async Task AcceptAsync(int order)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationOrders
            .Where(o => o.Id == order)
            .ExecuteUpdateAsync(o => o.SetProperty(x => x.State, LocationOrderState.Accepted));
    }
}

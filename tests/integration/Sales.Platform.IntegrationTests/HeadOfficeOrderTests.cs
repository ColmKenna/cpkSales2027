using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class HeadOfficeOrderTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_ShowTheOrderToHeadOfficeAndLockItForTheRep_When_TheCutOffAcceptsIt()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync("Cut-off cream"));
        int order = await StartAsync(rep, location, product);
        await site.RestrictAsync(product);
        using HttpClient headOffice = site.Browser(site.CreateAccount(["Head Office User"]));
        string page = $"/head-office/orders/{order}";
        Assert.Contains(@"href=""/head-office/orders""", await ReadAsync(headOffice, "/head-office/worklist"));

        // A draft is still the rep's own.
        await AssertStatusAsync(HttpStatusCode.NotFound, headOffice.GetAsync(page));

        await SubmitAsync(order);
        Assert.Contains($@"href=""{page}""", await ReadAsync(headOffice, "/head-office/orders?state=Pending"));
        string pending = await ReadAsync(headOffice, page);
        Assert.Contains("<h2>Pending</h2>", pending);
        Assert.Contains("<dt>Order cut-off</dt>", pending);
        AssertNoAcceptOrLineEdit(pending);
        using HttpClient browser = site.Browser(rep);
        string editPage = $"/rep/locations/{location}/orders/{order}";
        Assert.Contains("You can change or cancel it until the order cut-off on", await ReadAsync(browser, editPage));

        await PassCutOffAsync(order);

        Assert.Contains($@"href=""{page}""", await ReadAsync(headOffice, "/head-office/orders"));
        Assert.DoesNotContain($@"href=""{page}""", await ReadAsync(headOffice, "/head-office/orders?state=Pending"));
        string accepted = await ReadAsync(headOffice, page);
        Assert.Contains("<h2>Accepted</h2>", accepted);
        Assert.Contains("released to the warehouse", accepted);
        Assert.Contains("<dt>Accepted</dt>", accepted);
        Assert.DoesNotContain("<dt>Order cut-off</dt>", accepted);
        AssertReadOnly(accepted);

        // Head Office sees the names of restricted products.
        Assert.Matches(@"(?s)Cut-off cream</strong> CUT-OFF CREAM\s*<div class=""source"">\s*3 outstanding\s*</div>\s*</div>\s*<span>3 at .1\.00 each: <strong>.3\.00</strong>", accepted);

        using HttpResponseMessage edit = await browser.GetAsync(editPage);
        Assert.Equal($"{editPage}/details", edit.Headers.Location?.OriginalString);
        string locked = await ReadAsync(browser, $"{editPage}/details");
        Assert.Contains("<h2>Accepted</h2>", locked);
        Assert.Contains("<dt>Accepted</dt>", locked);
        Assert.DoesNotContain("Edit or cancel Order", locked);
        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.Conflict,
            api.PostAsync($"/api/v1/staff/rep/locations/{location}/orders/{order}/cancellation", null));
    }

    [Fact]
    public async Task Should_ListEveryOrderOnceWithTheLatestFirst_When_ThereAreSeveralPages()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(-30);
        List<LocationOrder> orders;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();

            // Pairs submitted at the same moment, across the end of the page.
            orders = [.. Enumerable.Range(0, 53).Select(i => new LocationOrder
            {
                LocationId = location, RepId = rep.Subject, State = LocationOrderState.Cancelled,
                CapturedAtUtc = start, SubmittedAtUtc = start.AddMinutes(i / 2)
            })];
            foreach (LocationOrder order in orders)
            {
                db.LocationOrders.Add(order);
                await db.SaveChangesAsync();
            }
        }

        using HttpClient api = site.Api(site.CreateAccount(["Head Office User"]));
        const string path = "/api/v1/staff/head-office/orders?state=Cancelled";
        ListPage first = (await api.GetFromJsonAsync<ListPage>(path))!;
        ListPage second = (await api.GetFromJsonAsync<ListPage>($"{path}&after={first.Next}"))!;

        Assert.Equal((50, 3, null), (first.Items.Length, second.Items.Length, second.Next));
        Assert.Equal(orders.Select(order => order.Id).Reverse(), first.Items.Concat(second.Items).Select(order => order.Id));
        using HttpClient browser = site.Browser(site.CreateAccount(["Head Office User"]));
        Assert.Contains($"state=Cancelled&after={first.Next}", await ReadAsync(browser, "/head-office/orders?state=Cancelled"));
        await AssertStatusAsync(HttpStatusCode.NotFound, api.GetAsync($"{path}&after=999999"));
        foreach (string state in new[] { "Draft", "99", "Nonsense" })
        {
            await AssertStatusAsync(HttpStatusCode.BadRequest, api.GetAsync($"/api/v1/staff/head-office/orders?state={state}"));
            await AssertStatusAsync(HttpStatusCode.BadRequest, browser.GetAsync($"/head-office/orders?state={state}"));
        }
    }

    [Fact]
    public async Task Should_RefuseOrders_When_TheCallerIsNotHeadOffice()
    {
        using HttpClient anonymous = site.Api();
        using HttpClient others = site.Api(site.CreateAccount(["Sales Manager", "Field Salesperson"]));
        foreach (string path in new[] { "?state=Accepted", "/1" })
        {
            await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.GetAsync($"/api/v1/staff/head-office/orders{path}"));
            await AssertStatusAsync(HttpStatusCode.Forbidden, others.GetAsync($"/api/v1/staff/head-office/orders{path}"));
        }
    }

    // Signing out is the only form that every staff page has.
    private static void AssertReadOnly(string html)
    {
        string main = html[html.IndexOf("<main", StringComparison.Ordinal)..html.IndexOf("</main>", StringComparison.Ordinal)];
        Assert.DoesNotContain("<form", main);
        Assert.DoesNotContain("<button", main);
        Assert.DoesNotContain("<input", main);
    }

    // Pending orders may be held or rejected, never manually accepted or edited line by line.
    private static void AssertNoAcceptOrLineEdit(string html)
    {
        string main = html[html.IndexOf("<main", StringComparison.Ordinal)..html.IndexOf("</main>", StringComparison.Ordinal)];
        Assert.DoesNotContain("Accept Order", main);
        Assert.DoesNotContain("Release Order", main);
        Assert.DoesNotContain("Price Override", main);
        Assert.DoesNotContain("Give free", main);
    }

    private async Task<int> StartAsync(StaffSite.Account rep, int location, Guid product)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        DraftOrderResult result = await scope.ServiceProvider.GetRequiredService<DraftOrderStore>()
            .StartAsync(location, rep.Subject, Guid.NewGuid(), new OrderEntry(product, 3));
        return result.OrderId!.Value;
    }

    // The product is restricted by now, so the rep could not submit it themselves.
    private async Task SubmitAsync(int order)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        LocationOrder stored = await db.LocationOrders.Include(o => o.Lines).SingleAsync(o => o.Id == order);
        Assert.Single(stored.Lines).UnitPrice = 1m;
        stored.State = LocationOrderState.Pending;
        stored.SubmittedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
    }

    /// <summary>Makes the order one from yesterday, whose cut-off has passed, and accepts what is due.</summary>
    private async Task PassCutOffAsync(int order)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        DateTimeOffset yesterday = DateTimeOffset.UtcNow.AddDays(-1);
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationOrders
            .Where(o => o.Id == order)
            .ExecuteUpdateAsync(o => o.SetProperty(x => x.SubmittedAtUtc, yesterday));
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<OrderAcceptanceStore>().AcceptDueAsync());
    }

    private sealed record ListPage(ListedOrder[] Items, int? Next);

    private sealed record ListedOrder(int Id);
}

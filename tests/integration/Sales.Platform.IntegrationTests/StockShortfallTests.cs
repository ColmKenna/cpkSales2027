using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class StockShortfallTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_ValidateStockEndpoint_And_RequireHeadOfficeRole()
    {
        (StaffSite.Account rep, _) = await site.AddRepAsync();
        Guid eachProduct = Assert.Single(await site.AddProductsAsync($"STK-{Guid.NewGuid():N}"[..12]));
        Guid kgProduct;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            CatalogStore catalog = scope.ServiceProvider.GetRequiredService<CatalogStore>();
            kgProduct = (await catalog.TryAddAsync(
                $"KG-{Guid.NewGuid():N}"[..12], "Powder", 12m,
                measure: new ProductMeasure(UnitOfMeasure.Kilogram, 0.5m, 0.5m))).Item!.Id;
        }

        using HttpClient repApi = site.Api(rep);
        using HttpClient hoApi = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));

        await AssertStatusAsync(HttpStatusCode.Forbidden,
            repApi.PutAsJsonAsync($"/api/v1/staff/head-office/products/{eachProduct}/stock", new { onHand = 5 }));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            hoApi.GetAsync($"/api/v1/staff/head-office/products/{Guid.NewGuid()}/stock"));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            hoApi.PutAsJsonAsync($"/api/v1/staff/head-office/products/{eachProduct}/stock", new { onHand = -1 }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            hoApi.PutAsJsonAsync($"/api/v1/staff/head-office/products/{eachProduct}/stock", new { onHand = 2.5 }));
        await AssertStatusAsync(HttpStatusCode.OK,
            hoApi.PutAsJsonAsync($"/api/v1/staff/head-office/products/{kgProduct}/stock", new { onHand = 12.5 }));
        await AssertStatusAsync(HttpStatusCode.OK,
            hoApi.GetAsync($"/api/v1/staff/head-office/products/{kgProduct}/stock"));
    }

    [Fact]
    public async Task Should_ShowShortfallAnnotations_BeforeAndAfterCutOff_And_ClearOnDespatch()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        string name = $"{key}-SHORT";
        Guid product = Assert.Single(await site.AddProductsAsync(name));

        using HttpClient hoApi = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        await AssertStatusAsync(HttpStatusCode.OK,
            hoApi.PutAsJsonAsync($"/api/v1/staff/head-office/products/{product}/stock", new { onHand = 10 }));

        int order = await SubmitOrderAsync(rep, location, (product, 14m));
        string pendingPage = await ReadAsync(headOffice, $"/head-office/orders/{order}");
        Assert.Contains(
            $"Stock shortfall: {name} is short by 4 (14 needed across open Orders, 10 on hand) — will route to Stock Allocation at cut-off",
            pendingPage);

        // Hold order -> annotation switches to "if released".
        int rev = await GetRevisionAsync(order);
        await AssertStatusAsync(HttpStatusCode.OK,
            hoApi.PostAsJsonAsync($"/api/v1/staff/head-office/orders/{order}/hold",
                new { revision = rev, note = "Hold check" }));
        string heldPage = await ReadAsync(headOffice, $"/head-office/orders/{order}");
        Assert.Contains(
            $"Stock shortfall: {name} is short by 4 (14 needed across open Orders, 10 on hand) — will route to Stock Allocation if released",
            heldPage);

        // Release order -> Accepted, read-only, routed to Stock Allocation.
        rev = await GetRevisionAsync(order);
        await AssertStatusAsync(HttpStatusCode.OK,
            hoApi.PostAsJsonAsync($"/api/v1/staff/head-office/orders/{order}/release", new { revision = rev }));
        string acceptedPage = await ReadAsync(headOffice, $"/head-office/orders/{order}");
        Assert.Contains(
            $"Stock shortfall: {name} is short by 4 (14 outstanding, 10 on hand) — routed to Stock Allocation",
            acceptedPage);
        Assert.Contains("Shortfall — routed to Stock Allocation as Outstanding", acceptedPage);
        AssertReadOnly(acceptedPage);

        // Full despatch clears the shortfall annotation live.
        rev = await GetRevisionAsync(order);
        DateOnly today;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            today = scope.ServiceProvider.GetRequiredService<BusinessCalendar>().Today;
        await AssertStatusAsync(HttpStatusCode.OK,
            hoApi.PostAsJsonAsync($"/api/v1/staff/head-office/orders/{order}/despatches", new
            {
                submissionId = Guid.NewGuid(),
                revision = rev,
                despatchedOn = today,
                lines = new[] { new { productId = product, quantity = 14m } }
            }));
        string despatchedPage = await ReadAsync(headOffice, $"/head-office/orders/{order}");
        Assert.DoesNotContain("Stock shortfall:", despatchedPage);
        Assert.DoesNotContain("Shortfall — routed to Stock Allocation as Outstanding", despatchedPage);
    }

    [Fact]
    public async Task Should_ShowOversoldAndStockShortfall_ForAcceptedRunOutOrders()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        string name = $"{key}-RO";
        Guid product = Assert.Single(await site.AddProductsAsync(name));

        using HttpClient hoApi = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        await AssertStatusAsync(HttpStatusCode.OK,
            hoApi.PutAsJsonAsync($"/api/v1/staff/head-office/products/{product}/availability",
                new { markedAs = "RunOut", runOutQuantity = 5, unit = "Each" }));

        int first = await SubmitOrderAsync(rep, location, (product, 4m));
        int second = await SubmitOrderAsync(rep, location, (product, 4m));
        await PassCutOffAsync(first, second);

        string page = await ReadAsync(headOffice, $"/head-office/orders/{first}");
        Assert.Contains($"Oversold: {name} is oversold by 3 across Run-out Orders", page);
        Assert.Contains(
            $"Stock shortfall: {name} is short by 3 (8 outstanding, 5 on hand) — routed to Stock Allocation",
            page);
        Assert.Contains("Shortfall — routed to Stock Allocation as Outstanding", page);
        AssertReadOnly(page);
    }

    private static void AssertReadOnly(string html)
    {
        string main = html[html.IndexOf("<main", StringComparison.Ordinal)..html.IndexOf("</main>", StringComparison.Ordinal)];
        Assert.DoesNotContain("<form", main);
        Assert.DoesNotContain("<button", main);
        Assert.DoesNotContain("<input", main);
    }

    private async Task<int> SubmitOrderAsync(
        StaffSite.Account rep, int location, params (Guid ProductId, decimal Quantity)[] lines)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var order = new LocationOrder
        {
            LocationId = location,
            RepId = rep.Subject,
            State = LocationOrderState.Pending,
            CapturedAtUtc = now,
            SubmittedAtUtc = now
        };
        foreach ((Guid productId, decimal quantity) in lines)
        {
            order.Lines.Add(new LocationOrderLine
            {
                ProductId = productId,
                Quantity = quantity,
                Unit = UnitOfMeasure.Each,
                UnitPrice = 1m
            });
        }

        db.LocationOrders.Add(order);
        await db.SaveChangesAsync();
        return order.Id;
    }

    private async Task<int> GetRevisionAsync(int orderId)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationOrders
            .Where(o => o.Id == orderId)
            .Select(o => o.Revision)
            .SingleAsync();
    }

    private async Task PassCutOffAsync(params int[] orderIds)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        DateTimeOffset yesterday = DateTimeOffset.UtcNow.AddDays(-1);
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationOrders
            .Where(o => orderIds.Contains(o.Id))
            .ExecuteUpdateAsync(o => o.SetProperty(x => x.SubmittedAtUtc, yesterday));
        await scope.ServiceProvider.GetRequiredService<OrderAcceptanceStore>().AcceptDueAsync();
    }
}

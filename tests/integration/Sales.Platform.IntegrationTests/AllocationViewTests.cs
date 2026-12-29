using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class AllocationViewTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_RequireHeadOfficeRole_And_ReturnNotFoundForMissingProduct()
    {
        (StaffSite.Account rep, _) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync($"AV-RBAC-{Guid.NewGuid():N}"[..16]));

        using HttpClient repApi = site.Api(rep);
        using HttpClient repBrowser = site.Browser(rep);
        using HttpClient hoApi = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));

        await AssertStatusAsync(HttpStatusCode.Forbidden,
            repApi.GetAsync($"/api/v1/staff/head-office/stock-allocation/products/{product}"));
        using HttpResponseMessage page = await repBrowser.GetAsync($"/head-office/short-products/{product}");
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        await AssertStatusAsync(HttpStatusCode.NotFound,
            hoApi.GetAsync($"/api/v1/staff/head-office/stock-allocation/products/{Guid.NewGuid()}"));
    }

    [Fact]
    public async Task Should_ShowProposedSplit_RecalculateManually_And_IncludeIncomingPool_OnH10()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        string spfName = $"{key}-SPF30";
        Guid[] products = await site.AddProductsAsync(spfName, $"{key}-OTHER");
        Guid spf30 = products[0], other = products[1];

        using HttpClient hoApi = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        try
        {
            await SetOnHandAsync(hoApi, spf30, 120m);
            await SetOnHandAsync(hoApi, other, 1m);

            using HttpResponseMessage incomingResp = await hoApi.PostAsJsonAsync(
                $"/api/v1/staff/head-office/products/{spf30}/stock/incoming",
                new { quantity = 200, expectedOn = "2026-10-28", note = "PO-200" });
            Assert.Equal(HttpStatusCode.OK, incomingResp.StatusCode);
            string incomingJson = await incomingResp.Content.ReadAsStringAsync();
            using var doc = System.Text.Json.JsonDocument.Parse(incomingJson);
            int incomingId = doc.RootElement.GetProperty("id").GetInt32();

            DateTimeOffset t0 = DateTimeOffset.UtcNow.AddDays(-2);
            // Multi-blocked older order
            int multiOld = await AddAcceptedOrderAsync(rep, location, t0, (spf30, 30m), (other, 5m));
            // 3 Sole Blockers (newer than multiOld)
            int sole1 = await AddAcceptedOrderAsync(rep, location, t0.AddHours(1), (spf30, 40m));
            int sole2 = await AddAcceptedOrderAsync(rep, location, t0.AddHours(2), (spf30, 40m));
            int sole3 = await AddAcceptedOrderAsync(rep, location, t0.AddHours(3), (spf30, 40m));
            // Newer multi-blocked order
            int multiNew = await AddAcceptedOrderAsync(rep, location, t0.AddHours(4), (spf30, 30m));

            // H-08 links to H-10.
            string shortPage = await ReadAsync(headOffice, "/head-office/short-products");
            Assert.Contains($"href=\"/head-office/short-products/{spf30}\"", shortPage);

            // H-10 ranks Sole Blockers before multiOld and shows 3 orders complete, 2 still short.
            string allocPath = $"/head-office/short-products/{spf30}";
            string html = await ReadAsync(headOffice, allocPath);
            Assert.Contains("3 orders complete, 2 still short", html);
            Assert.Contains("Sole Blocker", html);
            Assert.True(html.IndexOf($"id=\"alloc-order-{sole1}\"", StringComparison.Ordinal) <
                        html.IndexOf($"id=\"alloc-order-{multiOld}\"", StringComparison.Ordinal));
            Assert.Contains("/js/allocation.js", html);

            string invalid = await PostPageAsync(headOffice, $"{allocPath}?handler=Recalculate", html,
                ($"Allocations[{sole1}]", "41"));
            Assert.Contains("Cannot allocate more than", invalid);
            Assert.Contains("aria-invalid=\"true\"", invalid);
            Assert.Contains($"for Order {sole1}</span>", invalid);

            // Manual recalculate: lower sole1 to 20 -> 2 orders complete, 3 still short.
            string recalc = await PostPageAsync(
                headOffice, $"{allocPath}?handler=Recalculate", html,
                ($"Allocations[{sole1}]", "20"),
                ($"Allocations[{sole2}]", "40"),
                ($"Allocations[{sole3}]", "40"),
                ($"Allocations[{multiNew}]", "0"),
                ($"Allocations[{multiOld}]", "0"));
            Assert.Contains("2 orders complete, 3 still short", recalc);

            // Over-allocation warning appears on server recalculate.
            string over = await PostPageAsync(
                headOffice, $"{allocPath}?handler=Recalculate", html,
                ($"Allocations[{sole1}]", "40"),
                ($"Allocations[{sole2}]", "40"),
                ($"Allocations[{sole3}]", "40"),
                ($"Allocations[{multiNew}]", "30"),
                ($"Allocations[{multiOld}]", "0"));
            Assert.Contains("<span id=\"allocation-over-amount\">30</span>", over);
            Assert.DoesNotContain("id=\"allocation-over-warning\" class=\"alert alert-warning\" role=\"alert\" hidden", over);

            // Include Incoming 200 and reset to Proposed Split -> pool 320, 5 orders complete, 0 still short.
            string withIncoming = await PostPageAsync(
                headOffice, $"{allocPath}?handler=ProposedSplit", html,
                ("IncludedIncomingIds", $"{incomingId}"));
            Assert.Contains("5 orders complete, 0 still short", withIncoming);
            Assert.Contains(">320<", withIncoming);
        }
        finally
        {
            await SetOnHandAsync(hoApi, spf30, 500m);
            await SetOnHandAsync(hoApi, other, 500m);
        }
    }

    private static Task SetOnHandAsync(HttpClient hoApi, Guid productId, decimal onHand) =>
        AssertStatusAsync(HttpStatusCode.OK,
            hoApi.PutAsJsonAsync($"/api/v1/staff/head-office/products/{productId}/stock", new { onHand }));

    private async Task<int> AddAcceptedOrderAsync(
        StaffSite.Account rep,
        int location,
        DateTimeOffset acceptedAt,
        params (Guid ProductId, decimal Quantity)[] lines)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var order = new LocationOrder
        {
            LocationId = location,
            RepId = rep.Subject,
            State = LocationOrderState.Accepted,
            CapturedAtUtc = acceptedAt,
            SubmittedAtUtc = acceptedAt,
            AcceptedAtUtc = acceptedAt
        };
        foreach ((Guid productId, decimal quantity) in lines)
        {
            order.Lines.Add(new LocationOrderLine
            {
                ProductId = productId,
                Quantity = quantity,
                Unit = UnitOfMeasure.Each,
                UnitPrice = 10m
            });
        }

        db.LocationOrders.Add(order);
        await db.SaveChangesAsync();
        return order.Id;
    }
}

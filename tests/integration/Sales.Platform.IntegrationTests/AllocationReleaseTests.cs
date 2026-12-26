using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class AllocationReleaseTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_RequireHeadOfficeRole_ForReleaseEndpointsAndPage()
    {
        (StaffSite.Account rep, _) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync($"AR-RBAC-{Guid.NewGuid():N}"[..16]));

        using HttpClient repApi = site.Api(rep);
        using HttpClient repBrowser = site.Browser(rep);

        await AssertStatusAsync(HttpStatusCode.Forbidden,
            repApi.PostAsJsonAsync($"/api/v1/staff/head-office/stock-allocation/products/{product}/releases/preview",
                new { entries = Array.Empty<object>() }));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            repApi.PostAsJsonAsync($"/api/v1/staff/head-office/stock-allocation/products/{product}/releases",
                new { submissionId = Guid.NewGuid(), entries = Array.Empty<object>() }));
        using HttpResponseMessage getRedirect = await repBrowser.GetAsync($"/head-office/short-products/{product}/release");
        Assert.Equal(HttpStatusCode.Forbidden, getRedirect.StatusCode);
    }

    [Fact]
    public async Task Should_ReleasePartially_FlagPassedOver_ShowQueuedOnH02_And_PartlyDespatchedLiveToRep()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Guid spf30 = Assert.Single(await site.AddProductsAsync($"{key}-REL"));

        using HttpClient hoApi = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient repBrowser = site.Browser(rep);

        try
        {
            await SetOnHandAsync(hoApi, spf30, 60m);
            DateTimeOffset t0 = DateTimeOffset.UtcNow.AddDays(-2);
            int order1 = await AddAcceptedOrderAsync(rep, location, t0, (spf30, 80m));
            int order2 = await AddAcceptedOrderAsync(rep, location, t0.AddHours(1), (spf30, 40m));

            string allocPath = $"/head-office/short-products/{spf30}";
            string allocHtml = await ReadAsync(headOffice, allocPath);

            // Preview batch release on H-11: 60 to order1, 0 to order2.
            string previewHtml = await PostPageAsync(
                headOffice, $"/head-office/short-products/{spf30}/release?handler=Preview", allocHtml,
                ($"Allocations[{order1}]", "60"),
                ($"Allocations[{order2}]", "0"));
            Assert.Contains("Release Allocation", previewHtml);
            Assert.Contains("Will be marked Passed Over", previewHtml);
            Assert.Contains("Confirm Release", previewHtml);

            // Confirm release from H-11.
            string submissionId = ExtractHiddenValue(previewHtml, "SubmissionId");
            using HttpResponseMessage confirm = await PostAsync(
                headOffice, $"/head-office/short-products/{spf30}/release?handler=Confirm", previewHtml,
                ("SubmissionId", submissionId),
                ("Lines[0].OrderId", $"{order1}"), ("Lines[0].Quantity", "60"),
                ("Lines[1].OrderId", $"{order2}"), ("Lines[1].Quantity", "0"));
            Assert.Equal(HttpStatusCode.Redirect, confirm.StatusCode);

            // H-02 shows queued quantity (read-only).
            string h02 = await ReadAsync(headOffice, $"/head-office/orders/{order1}");
            Assert.Contains("60 queued to warehouse", h02);
            string main = h02[h02.IndexOf("<main", StringComparison.Ordinal)..h02.IndexOf("</main>", StringComparison.Ordinal)];
            Assert.DoesNotContain("<form", main);
            Assert.DoesNotContain("<button", main);
            Assert.DoesNotContain("<input", main);

            // H-10 shows order1 waiting for 20 and order2 Passed over previously.
            string afterAlloc = await ReadAsync(headOffice, allocPath);
            Assert.Contains("Passed over previously", afterAlloc);
            Assert.Contains("Outstanding: 20", afterAlloc);

            // Record despatch of 60 on order1 -> Rep sees Accepted, partly despatched live.
            DateOnly today;
            await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
                today = scope.ServiceProvider.GetRequiredService<BusinessCalendar>().Today;
            await AssertStatusAsync(HttpStatusCode.OK,
                hoApi.PostAsJsonAsync($"/api/v1/staff/head-office/orders/{order1}/despatches", new
                {
                    submissionId = Guid.NewGuid(),
                    revision = 0,
                    despatchedOn = today,
                    lines = new[] { new { productId = spf30, quantity = 60m } }
                }));

            string repOrder = await ReadAsync(repBrowser, $"/rep/locations/{location}/orders/{order1}/details");
            Assert.Contains("Accepted, partly despatched", repOrder);
        }
        finally
        {
            await SetOnHandAsync(hoApi, spf30, 500m);
        }
    }

    [Fact]
    public async Task Should_BlockClosedLocation_And_RunOutCapExceeded_OnH11()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Guid product = Assert.Single(await site.AddProductsAsync($"{key}-GUARD"));

        using HttpClient hoApi = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        try
        {
            await SetOnHandAsync(hoApi, product, 50m);
            DateTimeOffset t0 = DateTimeOffset.UtcNow.AddDays(-1);
            int order = await AddAcceptedOrderAsync(rep, location, t0, (product, 20m));

            await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            {
                OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
                db.PermanentClosures.Add(new PermanentClosure
                {
                    LocationId = location, ClosedAtUtc = t0, ClosedById = "ho-1"
                });
                await db.SaveChangesAsync();
            }

            string allocHtml = await ReadAsync(headOffice, $"/head-office/short-products/{product}");
            string blockedClosed = await PostPageAsync(
                headOffice, $"/head-office/short-products/{product}/release?handler=Preview", allocHtml,
                ($"Allocations[{order}]", "20"));
            Assert.Contains("Exceptions blocking release", blockedClosed);
            Assert.Contains("permanently closed", blockedClosed);
            Assert.DoesNotContain("Confirm Release", blockedClosed);

            // Reopen and set Run-out quantity lower than requested release.
            await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            {
                OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
                db.PermanentClosures.RemoveRange(db.PermanentClosures.Where(c => c.LocationId == location));
                await db.SaveChangesAsync();
            }

            await AssertStatusAsync(HttpStatusCode.OK,
                hoApi.PutAsJsonAsync($"/api/v1/staff/head-office/products/{product}/availability",
                    new { markedAs = "RunOut", runOutQuantity = 10, unit = "Each" }));
            string blockedCap = await PostPageAsync(
                headOffice, $"/head-office/short-products/{product}/release?handler=Preview", allocHtml,
                ($"Allocations[{order}]", "20"));
            Assert.Contains("Run-out cap exceeded", blockedCap);
            Assert.DoesNotContain("Confirm Release", blockedCap);
        }
        finally
        {
            await SetOnHandAsync(hoApi, product, 500m);
        }
    }

    private static string ExtractHiddenValue(string html, string name)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            html, $@"name=""{System.Text.RegularExpressions.Regex.Escape(name)}""\s+value=""([^""]+)""");
        Assert.True(match.Success, $"Hidden field {name} not found.");
        return match.Groups[1].Value;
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

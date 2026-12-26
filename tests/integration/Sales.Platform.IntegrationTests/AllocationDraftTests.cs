using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class AllocationDraftTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_RequireHeadOfficeRole_ForDraftEndpoints()
    {
        (StaffSite.Account rep, _) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync($"AD-RBAC-{Guid.NewGuid():N}"[..16]));
        using HttpClient repApi = site.Api(rep);

        await AssertStatusAsync(HttpStatusCode.Forbidden,
            repApi.PutAsJsonAsync($"/api/v1/staff/head-office/stock-allocation/products/{product}/draft",
                new { entries = Array.Empty<object>() }));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            repApi.DeleteAsync($"/api/v1/staff/head-office/stock-allocation/products/{product}/draft"));
    }

    [Fact]
    public async Task Should_ResumeDraftAcrossSessions_SurfaceNewOrders_BlockOverAllocated_And_Discard()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Guid spf30 = Assert.Single(await site.AddProductsAsync($"{key}-DRAFT"));

        using HttpClient hoApi = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient session1 = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient session2 = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        try
        {
            await SetOnHandAsync(hoApi, spf30, 120m);
            DateTimeOffset t0 = DateTimeOffset.UtcNow.AddDays(-2);
            int order1 = await AddAcceptedOrderAsync(rep, location, t0, (spf30, 80m));
            int order2 = await AddAcceptedOrderAsync(rep, location, t0.AddHours(1), (spf30, 60m));

            string allocPath = $"/head-office/short-products/{spf30}";
            string form = await ReadAsync(session1, allocPath);

            // Save Draft for 120 units (80 + 40).
            using HttpResponseMessage save = await PostAsync(
                session1, $"{allocPath}?handler=SaveDraft", form,
                ($"Allocations[{order1}]", "80"),
                ($"Allocations[{order2}]", "40"));
            Assert.Equal(HttpStatusCode.Redirect, save.StatusCode);

            // H-08 shows Draft badge and Resume allocation link.
            string shortPage = await ReadAsync(session2, "/head-office/short-products");
            Assert.Contains("Draft allocation saved", shortPage);
            Assert.Contains("Resume allocation", shortPage);

            // On Hand drops to 100 and a new Waiting Order arrives.
            await SetOnHandAsync(hoApi, spf30, 100m);
            int newOrder = await AddAcceptedOrderAsync(rep, location, t0.AddHours(2), (spf30, 30m));

            // Reopen in a second Head Office session.
            string resumed = await ReadAsync(session2, allocPath);
            Assert.Contains("Resumed Draft Allocation saved", resumed);
            Assert.Contains("1 new waiting Order arrived", resumed);
            Assert.Contains("New waiting Order", resumed);
            Assert.True(resumed.IndexOf($"id=\"alloc-order-{newOrder}\"", StringComparison.Ordinal) <
                        resumed.IndexOf($"id=\"alloc-order-{order1}\"", StringComparison.Ordinal));
            Assert.Contains("<span id=\"allocation-over-amount\">20</span>", resumed);
            Assert.Contains("disabled", resumed[resumed.IndexOf("data-release-button", StringComparison.Ordinal)..]);

            // Server-side H-11 preview also blocks 120 against 100.
            string blockedPreview = await PostPageAsync(
                session2, $"/head-office/short-products/{spf30}/release?handler=Preview", resumed,
                ($"Allocations[{order1}]", "80"),
                ($"Allocations[{order2}]", "40"),
                ($"Allocations[{newOrder}]", "0"));
            Assert.Contains("Over-allocated", blockedPreview);
            Assert.DoesNotContain("Confirm Release", blockedPreview);

            // Discard Draft removes it cleanly.
            using HttpResponseMessage discard = await PostAsync(
                session2, $"{allocPath}?handler=DiscardDraft", resumed);
            Assert.Equal(HttpStatusCode.Redirect, discard.StatusCode);
            string fresh = await ReadAsync(session2, allocPath);
            Assert.DoesNotContain("Resumed Draft Allocation saved", fresh);
        }
        finally
        {
            await SetOnHandAsync(hoApi, spf30, 500m);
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

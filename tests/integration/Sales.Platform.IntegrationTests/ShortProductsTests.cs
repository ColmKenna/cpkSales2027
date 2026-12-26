using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class ShortProductsTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_RequireHeadOfficeRole_ForShortProductsEndpointAndPage()
    {
        (StaffSite.Account rep, _) = await site.AddRepAsync();
        using HttpClient repApi = site.Api(rep);
        using HttpClient repBrowser = site.Browser(rep);

        await AssertStatusAsync(HttpStatusCode.Forbidden,
            repApi.GetAsync("/api/v1/staff/head-office/stock-allocation/short-products"));
        using HttpResponseMessage page = await repBrowser.GetAsync("/head-office/short-products");
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
    }

    [Fact]
    public async Task Should_ShowEmptyState_When_NoProductsAreShort()
    {
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string page = await ReadAsync(headOffice, "/head-office/short-products");
        Assert.Contains("<h1>Short Products (0)</h1>", page);
        Assert.Contains("No products are short.", page);

        string worklist = await ReadAsync(headOffice, "/head-office/worklist");
        Assert.Contains("<h2>Short Products (0)</h2>", worklist);
        Assert.Contains("href=\"/head-office/short-products\"", worklist);
    }

    [Fact]
    public async Task Should_ListThreeShortProductsOrderedByPressure_OnShortProductsAndWorklist()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        string twoName = $"{key}-TWO", olderName = $"{key}-OLDER", newerName = $"{key}-NEWER", plentyName = $"{key}-OK";
        Guid[] eachProducts = await site.AddProductsAsync(twoName, olderName, plentyName);
        Guid twoOrders = eachProducts[0], oneOlder = eachProducts[1], plenty = eachProducts[2];
        Guid oneNewer;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            CatalogStore catalog = scope.ServiceProvider.GetRequiredService<CatalogStore>();
            oneNewer = (await catalog.TryAddAsync(
                newerName, newerName, 12m,
                measure: new ProductMeasure(UnitOfMeasure.Kilogram, 0.5m, 0.5m))).Item!.Id;
        }

        using HttpClient hoApi = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        try
        {
            await SetOnHandAsync(hoApi, twoOrders, 1m);
            await SetOnHandAsync(hoApi, oneOlder, 1m);
            await SetOnHandAsync(hoApi, oneNewer, 0.5m);
            await SetOnHandAsync(hoApi, plenty, 10m);

            DateTimeOffset baseTime = DateTimeOffset.UtcNow.AddDays(-2);
            int olderOrder = await AddAcceptedOrderAsync(rep, location, baseTime, (oneOlder, UnitOfMeasure.Each, 3m));
            await AddAcceptedOrderAsync(rep, location, baseTime.AddHours(1),
                (oneNewer, UnitOfMeasure.Kilogram, 2.5m), (plenty, UnitOfMeasure.Each, 5m));
            await AddAcceptedOrderAsync(rep, location, baseTime.AddHours(2), (twoOrders, UnitOfMeasure.Each, 2m));
            await AddAcceptedOrderAsync(rep, location, baseTime.AddHours(3), (twoOrders, UnitOfMeasure.Each, 2m));

            string queuePage = await ReadAsync(headOffice, "/head-office/short-products");
            Assert.Contains("<h1>Short Products (3)</h1>", queuePage);
            int twoIndex = queuePage.IndexOf(twoName, StringComparison.Ordinal);
            int olderIndex = queuePage.IndexOf(olderName, StringComparison.Ordinal);
            int newerIndex = queuePage.IndexOf(newerName, StringComparison.Ordinal);
            Assert.True(twoIndex > 0 && twoIndex < olderIndex && olderIndex < newerIndex);
            Assert.DoesNotContain(plentyName, queuePage);
            Assert.Contains("2 waiting Orders", queuePage);
            Assert.Contains("1 waiting Order", queuePage);
            Assert.Contains("2.5 kg outstanding", queuePage);

            string worklist = await ReadAsync(headOffice, "/head-office/worklist");
            Assert.Contains("<h2>Short Products (3)</h2>", worklist);
            Assert.Contains(twoName, worklist);
            Assert.Contains("href=\"/head-office/short-products\"", worklist);

            string orderPage = await ReadAsync(headOffice, $"/head-office/orders/{olderOrder}");
            Assert.Contains("Open Short Products", orderPage);
            Assert.Contains("href=\"/head-office/short-products\"", orderPage);
            string main = orderPage[orderPage.IndexOf("<main", StringComparison.Ordinal)..orderPage.IndexOf("</main>", StringComparison.Ordinal)];
            Assert.DoesNotContain("<form", main);
            Assert.DoesNotContain("<button", main);
            Assert.DoesNotContain("<input", main);
        }
        finally
        {
            await SetOnHandAsync(hoApi, twoOrders, 100m);
            await SetOnHandAsync(hoApi, oneOlder, 100m);
            await SetOnHandAsync(hoApi, oneNewer, 100m);
            await SetOnHandAsync(hoApi, plenty, 100m);
        }

        string cleared = await ReadAsync(headOffice, "/head-office/short-products");
        Assert.Contains("No products are short.", cleared);
    }

    private static Task SetOnHandAsync(HttpClient hoApi, Guid productId, decimal onHand) =>
        AssertStatusAsync(HttpStatusCode.OK,
            hoApi.PutAsJsonAsync($"/api/v1/staff/head-office/products/{productId}/stock", new { onHand }));

    private async Task<int> AddAcceptedOrderAsync(
        StaffSite.Account rep,
        int location,
        DateTimeOffset acceptedAt,
        params (Guid ProductId, UnitOfMeasure Unit, decimal Quantity)[] lines)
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
        foreach ((Guid productId, UnitOfMeasure unit, decimal quantity) in lines)
        {
            order.Lines.Add(new LocationOrderLine
            {
                ProductId = productId,
                Quantity = quantity,
                Unit = unit,
                UnitPrice = 1m
            });
        }

        db.LocationOrders.Add(order);
        await db.SaveChangesAsync();
        return order.Id;
    }
}

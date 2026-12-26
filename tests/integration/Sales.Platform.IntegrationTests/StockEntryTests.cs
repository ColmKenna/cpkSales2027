using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class StockEntryTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_RequireHeadOfficeRole_ForStockEntryPageAndIncomingEndpoints()
    {
        (StaffSite.Account rep, _) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync($"SE-RBAC-{Guid.NewGuid():N}"[..16]));

        using HttpClient repBrowser = site.Browser(rep);
        using HttpClient repApi = site.Api(rep);

        using HttpResponseMessage page = await repBrowser.GetAsync($"/head-office/products/{product}/stock");
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            repApi.PostAsJsonAsync($"/api/v1/staff/head-office/products/{product}/stock/incoming",
                new { quantity = 10, expectedOn = "2026-10-28" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            repApi.DeleteAsync($"/api/v1/staff/head-office/products/{product}/stock/incoming/1"));
    }

    [Fact]
    public async Task Should_RecordOnHandAndIncoming_UpdatePoolLive_And_ValidateByUnitOfMeasure()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        string spfName = $"{key}-SPF30";
        Guid spf30 = Assert.Single(await site.AddProductsAsync(spfName));
        Guid kgProduct;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            CatalogStore catalog = scope.ServiceProvider.GetRequiredService<CatalogStore>();
            kgProduct = (await catalog.TryAddAsync(
                $"{key}-KG", $"{key}-KG", 12m,
                measure: new ProductMeasure(UnitOfMeasure.Kilogram, 0.5m, 0.5m))).Item!.Id;
        }

        using HttpClient hoApi = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        try
        {
            // Link is visible on ProductDetails.
            string productPage = await ReadAsync(headOffice, $"/head-office/products/{spf30}");
            Assert.Contains($"href=\"/head-office/products/{spf30}/stock\"", productPage);

            await AddAcceptedOrderAsync(rep, location, (spf30, UnitOfMeasure.Each, 180m));

            string stockPath = $"/head-office/products/{spf30}/stock";
            string form = await ReadAsync(headOffice, stockPath);

            // Fractional OnHand is rejected for Each product.
            string badOnHand = await PostPageAsync(
                headOffice, $"{stockPath}?handler=OnHand", form, ("OnHand", "12.5"));
            Assert.Contains("Enter a whole number for a product sold as Each.", badOnHand);

            // Save OnHand 120.
            Assert.Equal(stockPath, await RedirectAsync(PostAsync(
                headOffice, $"{stockPath}?handler=OnHand", form, ("OnHand", "120"))));

            // Record Incoming 200 arriving 28 Oct with note.
            string afterOnHand = await ReadAsync(headOffice, stockPath);
            Assert.Contains("120", afterOnHand);
            Assert.Contains("Short by 60 against 1 waiting Order.", afterOnHand);
            Assert.Equal(stockPath, await RedirectAsync(PostAsync(
                headOffice, $"{stockPath}?handler=AddIncoming", afterOnHand,
                ("IncomingQuantity", "200"), ("ExpectedOn", "2026-10-28"), ("IncomingNote", "Container 77"))));

            string withIncoming = await ReadAsync(headOffice, stockPath);
            Assert.Contains("<dt>Incoming</dt>\n        <dd>200</dd>", withIncoming.Replace("\r\n", "\n"));
            Assert.Contains("Container 77", withIncoming);
            Assert.Contains("320", withIncoming);

            // H-08 Short Products shows live shortfall, incoming delivery, and link to H-09.
            string shortPage = await ReadAsync(headOffice, "/head-office/short-products");
            Assert.Contains(spfName, shortPage);
            Assert.Contains("short by 60", shortPage);
            Assert.Contains("200 incoming (next 28 Oct)", shortPage);
            Assert.Contains($"href=\"{stockPath}\"", shortPage);

            // Remove incoming delivery from H-09 -> disappears live from H-09 and H-08.
            int incomingId = ExtractIncomingId(withIncoming);
            Assert.Equal(stockPath, await RedirectAsync(PostAsync(
                headOffice, $"{stockPath}?handler=RemoveIncoming", withIncoming,
                ("incomingId", $"{incomingId}"))));
            string afterRemove = await ReadAsync(headOffice, stockPath);
            Assert.DoesNotContain("Container 77", afterRemove);
            Assert.DoesNotContain($"id=\"incoming-{incomingId}\"", afterRemove);
            Assert.DoesNotContain("200 incoming", await ReadAsync(headOffice, "/head-office/short-products"));

            // Decimal support on Kilogram product.
            string kgPath = $"/head-office/products/{kgProduct}/stock";
            string kgForm = await ReadAsync(headOffice, kgPath);
            Assert.Equal(kgPath, await RedirectAsync(PostAsync(
                headOffice, $"{kgPath}?handler=OnHand", kgForm, ("OnHand", "45.5"))));
            kgForm = await ReadAsync(headOffice, kgPath);
            Assert.Equal(kgPath, await RedirectAsync(PostAsync(
                headOffice, $"{kgPath}?handler=AddIncoming", kgForm,
                ("IncomingQuantity", "12.25"), ("ExpectedOn", "2026-10-30"), ("IncomingNote", "Drum 4"))));
            string kgSaved = await ReadAsync(headOffice, kgPath);
            Assert.Contains("45.5 kg", kgSaved);
            Assert.Contains("12.25 kg", kgSaved);
            Assert.Contains("57.75 kg", kgSaved);

            // Replenish SPF30 above 180 -> leaves Short Products live.
            Assert.Equal(stockPath, await RedirectAsync(PostAsync(
                headOffice, $"{stockPath}?handler=OnHand", await ReadAsync(headOffice, stockPath),
                ("OnHand", "200"))));
            Assert.DoesNotContain($"id=\"short-{spf30}\"", await ReadAsync(headOffice, "/head-office/short-products"));
        }
        finally
        {
            await AssertStatusAsync(HttpStatusCode.OK,
                hoApi.PutAsJsonAsync($"/api/v1/staff/head-office/products/{spf30}/stock", new { onHand = 500 }));
            await AssertStatusAsync(HttpStatusCode.OK,
                hoApi.PutAsJsonAsync($"/api/v1/staff/head-office/products/{kgProduct}/stock", new { onHand = 500 }));
        }
    }

    private static int ExtractIncomingId(string html)
    {
        System.Text.RegularExpressions.Match match =
            System.Text.RegularExpressions.Regex.Match(html, @"id=""incoming-(\d+)""");
        Assert.True(match.Success, "Expected an incoming delivery row on the page.");
        return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<string> RedirectAsync(Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }

    private async Task AddAcceptedOrderAsync(
        StaffSite.Account rep,
        int location,
        params (Guid ProductId, UnitOfMeasure Unit, decimal Quantity)[] lines)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        DateTimeOffset now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        var order = new LocationOrder
        {
            LocationId = location,
            RepId = rep.Subject,
            State = LocationOrderState.Accepted,
            CapturedAtUtc = now,
            SubmittedAtUtc = now,
            AcceptedAtUtc = now
        };
        foreach ((Guid productId, UnitOfMeasure unit, decimal quantity) in lines)
        {
            order.Lines.Add(new LocationOrderLine
            {
                ProductId = productId,
                Quantity = quantity,
                Unit = unit,
                UnitPrice = 10m
            });
        }

        db.LocationOrders.Add(order);
        await db.SaveChangesAsync();
    }
}

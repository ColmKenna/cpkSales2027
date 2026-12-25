using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Auth;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class FreeOfChargeTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_AddAFreeLineAtOnce_When_TheProductIsDiscontinuing()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = await AddProductAsync("Ending SPF30", ProductAvailability.Discontinuing);
        await AllowAsync(rep, 12);
        using HttpClient browser = site.Browser(rep);
        (string order, string review) = await StartAsync(browser, location, product);
        string open = $"{order}?tab=review&freeFor={product}", give = $"{order}?handler=Free&tab=review&freeFor={product}";
        Assert.Contains("Give free: Ending SPF30", await ReadAsync(browser, review));

        string popover = await ReadAsync(browser, open);
        Assert.Contains("You can give up to <strong>12</strong> on this Order. You have 12 of your 12 left this month.", popover);
        Assert.Contains("Enter 12 or less", await PostPageAsync(browser, give, popover, ("OrderQuantity", "13")));
        Assert.Contains("Enter a whole number, 1 or more",
            await PostPageAsync(browser, give, popover, ("OrderQuantity", "some")));

        using HttpResponseMessage given = await PostAsync(browser, give, popover, ("OrderQuantity", "4"));
        Assert.EndsWith($"#free-{product}", given.Headers.Location!.OriginalString);
        string draft = await ReadAsync(browser, review);
        Assert.Contains($"4 free of charge: <strong>{0m:C}</strong>", draft);
        Assert.Contains("You can give 8 more free of charge this month, out of 12.", draft);
        Assert.Contains($"Total without tax: <strong>{60m:C}</strong>", draft);
        Assert.Contains("Free (4): Ending SPF30, change quantity",
            await ReadAsync(browser, $"{order}?search=Ending+SPF30"));

        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, $"{order}?handler=Submit&tab=review", draft,
            ("Reviewed[0].ProductId", product.ToString()), ("Reviewed[0].Quantity", "6"), ("Reviewed[0].UnitPrice", "10.00"),
            ("Reviewed[1].ProductId", product.ToString()), ("Reviewed[1].Quantity", "4"), ("Reviewed[1].UnitPrice", "0")));
        string saved = await ReadAsync(browser, $"{order}/details");
        Assert.Contains($"6 at {10m:C} each: <strong>{60m:C}</strong>", saved);
        Assert.Contains($"4 at {0m:C} each: <strong>{0m:C}</strong>", saved);

        // The page showed a draft, so it can no longer change the order.
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, give, popover, ("OrderQuantity", "2")));
        Assert.Contains("4 free of charge", await ReadAsync(browser, review));
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(
            browser, $"{order}?handler=RemoveFree&tab=review&freeFor={product}", popover, ("WasPending", "true")));
        string pending = await ReadAsync(browser, review);
        Assert.DoesNotContain("4 free of charge", pending);
        Assert.Contains("You can give 12 more free of charge this month", pending);
    }

    [Fact]
    public async Task Should_StartTheOrder_When_TheFirstProductIsFree()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = await AddProductAsync("Free first", ProductAvailability.Discontinuing);
        await AllowAsync(rep, 5);
        using HttpClient browser = site.Browser(rep);
        string orders = $"/rep/locations/{location}/orders";
        string popover = await ReadAsync(browser, $"{orders}?search=Free+first&freeFor={product}");
        Assert.Contains("Free of charge: Free first", popover);

        using HttpResponseMessage started = await PostAsync(
            browser, $"{orders}?handler=Free&search=Free+first&freeFor={product}", popover,
            ("SubmissionId", Guid.NewGuid().ToString()), ("OrderQuantity", "5"));

        Assert.EndsWith($"#product-{product}", started.Headers.Location!.OriginalString);
        string pad = await ReadAsync(browser, started.Headers.Location.OriginalString.Split('#')[0]);
        Assert.Contains("Add to order: Free first", pad);
        Assert.Contains("Free (5): Free first", pad);
    }

    [Theory]
    [InlineData(ProductAvailability.Active, 12)]
    [InlineData(ProductAvailability.RunOut, 12)]
    [InlineData(ProductAvailability.Discontinuing, 0)]
    public async Task Should_NotOfferIt_When_TheProductOrTheAllowanceDoesNotAllowIt(ProductAvailability availability, int allowance)
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string name = $"Not free {availability}";
        Guid product = await AddProductAsync(name, availability);
        await AllowAsync(rep, allowance);
        using HttpClient browser = site.Browser(rep), api = site.Api(rep);
        (string order, string review) = await StartAsync(browser, location, product);

        foreach (string page in new[] { review, $"{review}&freeFor={product}", $"{order}?search={Uri.EscapeDataString(name)}" })
        {
            string shown = await ReadAsync(browser, page);
            Assert.Contains(name, shown);
            Assert.DoesNotContain("Give free", shown);
        }

        string path = $"/api/v1/staff/rep/locations/{location}/orders/{order.Split('/')[^1]}/lines/{product}/free";
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PutAsJsonAsync(path, new { quantity = 1 }));
        Assert.Contains("Nothing was saved, because the product is not being discontinued any more or you have nothing left", await PostPageAsync(
            browser, $"{order}?handler=Free&tab=review&freeFor={product}", await ReadAsync(browser, review), ("OrderQuantity", "1")));
    }

    [Fact]
    public async Task Should_RecordOneQuantity_When_TheWarehouseSendsAProductThatIsAlsoFree()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = await AddProductAsync("Sent both ways", ProductAvailability.Discontinuing);
        int order;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var accepted = new LocationOrder
            {
                LocationId = location, RepId = rep.Subject, State = LocationOrderState.Accepted, CapturedAtUtc = now,
                SubmittedAtUtc = now, AcceptedAtUtc = now,
                Lines =
                [
                    new LocationOrderLine { ProductId = product, Quantity = 6, UnitPrice = 10m },
                    new LocationOrderLine
                    {
                        ProductId = product, Quantity = 4, UnitPrice = 0m, IsFree = true,
                        GivenOn = new BusinessCalendar(TimeProvider.System).Today
                    }
                ]
            };
            db.LocationOrders.Add(accepted);
            await db.SaveChangesAsync();
            order = accepted.Id;
        }

        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        string form = $"/head-office/orders/{order}/despatch";
        string page = await ReadAsync(office, form);
        Assert.Contains("10 ordered", page);
        Assert.DoesNotContain("Lines[1]", page);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(office, form, page,
            ("SubmissionId", Guid.NewGuid().ToString()), ("Revision", "0"),
            ("DespatchedOn", RecordDespatchDate()), ("Lines[0].ProductId", product.ToString()), ("Lines[0].Quantity", "8")));
        Assert.Contains(@"value=""2""", await ReadAsync(office, form));
        Assert.Contains("2 outstanding", await ReadAsync(office, $"/head-office/orders/{order}"));

        static string RecordDespatchDate() => new BusinessCalendar(TimeProvider.System).Today.ToString("yyyy-MM-dd");
    }

    private static async Task<(string Order, string Review)> StartAsync(HttpClient browser, int location, Guid product)
    {
        string orders = $"/rep/locations/{location}/orders";
        using HttpResponseMessage started = await PostAsync(
            browser, $"{orders}?handler=Set&productId={product}", await ReadAsync(browser, orders),
            ("SubmissionId", Guid.NewGuid().ToString()), ("OrderQuantity", "6"));
        string order = started.Headers.Location!.OriginalString.Split('?')[0];
        return (order, $"{order}?tab=review");
    }

    private async Task AllowAsync(StaffSite.Account rep, int freePerMonth)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RepAllowanceStore>()
            .SetAsync(new StaffMember(rep.Subject, "Rep", null), new Allowances(0m, freePerMonth));
    }

    private async Task<Guid> AddProductAsync(string name, ProductAvailability availability)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        Guid product = (await scope.ServiceProvider.GetRequiredService<CatalogStore>()
            .TryAddAsync(name.ToUpperInvariant().Replace(' ', '-'), name, 10m)).Item!.Id;
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CatalogItems.Where(item => item.Id == product)
            .ExecuteUpdateAsync(item => item
                .SetProperty(i => i.MarkedAs, availability)
                .SetProperty(i => i.RunOutQuantity, availability == ProductAvailability.RunOut ? 100m : null)
                .SetProperty(i => i.RunOutSinceUtc, availability == ProductAvailability.RunOut ? DateTimeOffset.UtcNow : null));
        return product;
    }
}

using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class WatchedProductTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_ShowAndRemoveWatchedAnnotationOnHeadOfficeOrderDetail_When_ProductIsToggled()
    {
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        string watchedName = $"{key}-WATCHED", otherName = $"{key}-PLAIN";
        Guid[] products = await site.AddProductsAsync(watchedName, otherName);
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        int withWatched = await SubmitOrderAsync(rep, location, (products[0], false, 2m));
        int withOther = await SubmitOrderAsync(rep, location, (products[1], false, 1m));
        int withDuplicateLines = await SubmitOrderAsync(rep, location, (products[0], false, 2m), (products[0], true, 1m));

        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient repBrowser = site.Browser(rep);
        string productPage = $"/head-office/products/{products[0]}";
        string watchedOrderPage = $"/head-office/orders/{withWatched}";
        string otherOrderPage = $"/head-office/orders/{withOther}";
        string duplicateOrderPage = $"/head-office/orders/{withDuplicateLines}";

        Assert.DoesNotContain("Watched product:", await ReadAsync(headOffice, watchedOrderPage));

        // Mark as Watched with a note.
        string page = await WatchAsync(headOffice, productPage, "  Controlled batch  ");
        Assert.Contains("The product is marked as Watched, with your note.", page);
        Assert.Contains("<strong>Watched</strong>: Controlled batch", page);
        Assert.Contains("Unmark as Watched", page);

        // Pending Order Detail shows the annotation with no manual accept or line-edit controls.
        string pending = await ReadAsync(headOffice, watchedOrderPage);
        Assert.Contains($"<strong>Watched product: {watchedName} — Controlled batch</strong>", pending);
        AssertNoAcceptOrLineEdit(pending);

        // Other orders do not show it, and duplicate paid + FOC lines render it once.
        Assert.DoesNotContain("Watched product:", await ReadAsync(headOffice, otherOrderPage));
        string duplicated = await ReadAsync(headOffice, duplicateOrderPage);
        Assert.Equal(1, CountOccurrences(duplicated, $"Watched product: {watchedName} — Controlled batch"));

        // Reps never see the Watched annotation.
        string repOrder = await ReadAsync(repBrowser, $"/rep/locations/{location}/orders/{withWatched}/details");
        Assert.DoesNotContain("Watched product:", repOrder);
        Assert.DoesNotContain("Controlled batch", repOrder);

        // Accepted orders still carry it live while watched.
        await PassCutOffAsync(withWatched);
        string accepted = await ReadAsync(headOffice, watchedOrderPage);
        Assert.Contains("<h2>Accepted</h2>", accepted);
        Assert.Contains($"<strong>Watched product: {watchedName} — Controlled batch</strong>", accepted);
        AssertReadOnly(accepted);

        // Updating note to blank keeps it watched with the short annotation.
        string updatedPage = await WatchAsync(headOffice, productPage, "");
        Assert.Contains("The product is marked as Watched.", updatedPage);
        string withoutNote = await ReadAsync(headOffice, watchedOrderPage);
        Assert.Contains($"<strong>Watched product: {watchedName}</strong>", withoutNote);
        Assert.DoesNotContain("Controlled batch", withoutNote);

        // Unmarking removes the annotation live.
        string unmarkForm = await ReadAsync(headOffice, productPage);
        Assert.Equal(productPage, await RedirectAsync(
            PostAsync(headOffice, $"{productPage}?handler=Unwatch", unmarkForm)));
        string afterUnmark = await ReadAsync(headOffice, productPage);
        Assert.Contains("The product is no longer Watched.", afterUnmark);
        Assert.DoesNotContain("Unmark as Watched", afterUnmark);
        Assert.DoesNotContain("Watched product:", await ReadAsync(headOffice, watchedOrderPage));
    }

    [Fact]
    public async Task Should_RefuseWatchedChanges_When_UnauthorizedOrNoteTooLong()
    {
        Guid product = Assert.Single(await site.AddProductsAsync($"CHECK-{Guid.NewGuid():N}"[..16]));
        string endpoint = $"/api/v1/staff/head-office/products/{product}/watched";
        string tooLong = new('x', CatalogLimits.MaxWatchedNoteLength + 1);

        using HttpClient anonymous = site.Api();
        using HttpClient manager = site.Api(site.CreateAccount([StaffRoles.Manager]));
        using HttpClient rep = site.Api(site.CreateAccount([StaffRoles.Rep]));
        using HttpClient api = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.PutAsJsonAsync(endpoint, new { isWatched = true }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.PutAsJsonAsync(endpoint, new { isWatched = true }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, rep.PutAsJsonAsync(endpoint, new { isWatched = true }));
        await AssertStatusAsync(HttpStatusCode.NotFound,
            api.PutAsJsonAsync($"/api/v1/staff/head-office/products/{Guid.NewGuid()}/watched", new { isWatched = true }));
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            api.PutAsJsonAsync(endpoint, new { isWatched = true, note = tooLong }));

        string productPage = $"/head-office/products/{product}";
        string form = await ReadAsync(headOffice, productPage);
        string invalid = await PostPageAsync(
            headOffice, $"{productPage}?handler=Watch", form, ("WatchedNote", tooLong));
        Assert.Contains($"Enter a note of up to {CatalogLimits.MaxWatchedNoteLength} characters.", invalid);
    }

    private static int CountOccurrences(string text, string value) => text.Split(value).Length - 1;

    private static void AssertReadOnly(string html)
    {
        string main = html[html.IndexOf("<main", StringComparison.Ordinal)..html.IndexOf("</main>", StringComparison.Ordinal)];
        Assert.DoesNotContain("<form", main);
        Assert.DoesNotContain("<button", main);
        Assert.DoesNotContain("<input", main);
    }

    private static void AssertNoAcceptOrLineEdit(string html)
    {
        string main = html[html.IndexOf("<main", StringComparison.Ordinal)..html.IndexOf("</main>", StringComparison.Ordinal)];
        Assert.DoesNotContain("Accept Order", main);
        Assert.DoesNotContain("Release Order", main);
        Assert.DoesNotContain("Price Override", main);
        Assert.DoesNotContain("Give free", main);
    }

    private static async Task<string> WatchAsync(HttpClient headOffice, string productPage, string note)
    {
        string form = await ReadAsync(headOffice, productPage);
        Assert.Equal(productPage, await RedirectAsync(
            PostAsync(headOffice, $"{productPage}?handler=Watch", form, ("WatchedNote", note))));
        return await ReadAsync(headOffice, productPage);
    }

    private static async Task<string> RedirectAsync(Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }

    private async Task<int> SubmitOrderAsync(
        StaffSite.Account rep, int location, params (Guid ProductId, bool IsFree, decimal Quantity)[] lines)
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
        foreach ((Guid productId, bool isFree, decimal quantity) in lines)
        {
            order.Lines.Add(new LocationOrderLine
            {
                ProductId = productId,
                IsFree = isFree,
                Quantity = quantity,
                Unit = UnitOfMeasure.Each,
                UnitPrice = isFree ? 0m : 1m
            });
        }

        db.LocationOrders.Add(order);
        await db.SaveChangesAsync();
        return order.Id;
    }

    private async Task PassCutOffAsync(int orderId)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        DateTimeOffset yesterday = DateTimeOffset.UtcNow.AddDays(-1);
        await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationOrders
            .Where(o => o.Id == orderId)
            .ExecuteUpdateAsync(o => o.SetProperty(x => x.SubmittedAtUtc, yesterday));
        await scope.ServiceProvider.GetRequiredService<OrderAcceptanceStore>().AcceptDueAsync();
    }
}

using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class HeadOfficeOrderAnnotationTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_ShowRepFlagOnSavedOrderAndHeadOfficeOrderDetail_Until_CutOff()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync($"FLAG-{Guid.NewGuid():N}"[..14]));
        int order = await StartDraftAsync(rep, location, product, 2m);

        using HttpClient repBrowser = site.Browser(rep);
        using HttpClient repApi = site.Api(rep);
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        string reviewPage = $"/rep/locations/{location}/orders/{order}?tab=review";
        string form = await ReadAsync(repBrowser, reviewPage);
        string tooLong = new('x', CallLimits.MaxOrderFlagNoteLength + 1);

        // Validation error on page and API for note over limit.
        string invalid = await PostPageAsync(
            repBrowser, $"/rep/locations/{location}/orders/{order}?handler=Flag&tab=review", form,
            ("WasPending", "false"), ("IsFlagged", "true"), ("FlagNote", tooLong));
        Assert.Contains($"Enter a note of up to {CallLimits.MaxOrderFlagNoteLength} characters.", invalid);
        await AssertStatusAsync(HttpStatusCode.BadRequest,
            repApi.PutAsJsonAsync($"/api/v1/staff/rep/locations/{location}/orders/{order}/flag",
                new { isFlagged = true, note = tooLong, state = "Draft" }));

        // Flag draft via Review tab.
        Assert.Equal(reviewPage, await RedirectAsync(PostAsync(
            repBrowser, $"/rep/locations/{location}/orders/{order}?handler=Flag&tab=review", form,
            ("WasPending", "false"), ("IsFlagged", "true"), ("FlagNote", "  Early delivery please  "))));
        string afterFlag = await ReadAsync(repBrowser, reviewPage);
        Assert.Contains("Flagged this Order for Head Office.", afterFlag);

        // Submit and verify SavedOrder and H-02 both show the flag.
        await SubmitDraftAsync(rep, location, order, product, 2m);
        string saved = await ReadAsync(repBrowser, $"/rep/locations/{location}/orders/{order}/details");
        Assert.Contains("Flagged for Head Office", saved);
        Assert.Contains("Early delivery please", saved);

        string hoPage = $"/head-office/orders/{order}";
        string pending = await ReadAsync(headOffice, hoPage);
        Assert.Contains("Flagged by Rep: Early delivery please", pending);
        AssertNoAcceptOrLineEdit(pending);

        // Update flag to clear note while Pending.
        await AssertStatusAsync(HttpStatusCode.OK,
            repApi.PutAsJsonAsync($"/api/v1/staff/rep/locations/{location}/orders/{order}/flag",
                new { isFlagged = true, note = "   ", state = "Pending" }));
        Assert.Contains("Flagged by Rep for Head Office attention", await ReadAsync(headOffice, hoPage));

        // Clear flag while Pending.
        await AssertStatusAsync(HttpStatusCode.OK,
            repApi.PutAsJsonAsync($"/api/v1/staff/rep/locations/{location}/orders/{order}/flag",
                new { isFlagged = false, note = (string?)null, state = "Pending" }));
        Assert.DoesNotContain("Flagged by", await ReadAsync(headOffice, hoPage));

        // Locked after cut-off accepts it.
        await PassCutOffAsync(order);
        await AssertStatusAsync(HttpStatusCode.Conflict,
            repApi.PutAsJsonAsync($"/api/v1/staff/rep/locations/{location}/orders/{order}/flag",
                new { isFlagged = true, note = "Too late", state = "Pending" }));
    }

    [Fact]
    public async Task Should_ShowNewLocationUnavailableOversoldAndWatchedAnnotations_On_HeadOfficeOrderDetail()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string key = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        string runOutName = $"{key}-RUNOUT", retiringName = $"{key}-RETIRE";
        Guid[] products = await site.AddProductsAsync(runOutName, retiringName);

        using HttpClient hoApi = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        // Mark one product Watched and put it in Run-out with quantity 5.
        await AssertStatusAsync(HttpStatusCode.OK,
            hoApi.PutAsJsonAsync($"/api/v1/staff/head-office/products/{products[0]}/watched",
                new { isWatched = true, note = "Batch 7" }));
        await AssertStatusAsync(HttpStatusCode.OK,
            hoApi.PutAsJsonAsync($"/api/v1/staff/head-office/products/{products[0]}/availability",
                new { markedAs = "RunOut", runOutQuantity = 5, unit = "Each" }));

        int firstOrder = await SubmitOrderAsync(rep, location, isFlagged: true, "First order check",
            (products[0], 4m), (products[1], 1m));
        int secondOrder = await SubmitOrderAsync(rep, location, isFlagged: false, null, (products[0], 4m));

        // Retire the second product while the first order is Pending.
        await AssertStatusAsync(HttpStatusCode.OK,
            hoApi.PostAsync($"/api/v1/staff/head-office/products/{products[1]}/retirement", null));

        string firstPage = await ReadAsync(headOffice, $"/head-office/orders/{firstOrder}");
        Assert.Contains("Flagged by Rep: First order check", firstPage);
        Assert.Contains($"Watched product: {runOutName} — Batch 7", firstPage);
        Assert.Contains("New Location: no prior Accepted Orders for this Location", firstPage);
        Assert.Contains($"Unavailable line: {retiringName} is retired and will be removed at the order cut-off", firstPage);
        Assert.Contains($"Oversold: {runOutName} is oversold by 3 across Run-out Orders", firstPage);
        AssertNoAcceptOrLineEdit(firstPage);

        // Pass cut-off on the first order only.
        await PassCutOffAsync(firstOrder);
        string acceptedFirst = await ReadAsync(headOffice, $"/head-office/orders/{firstOrder}");
        Assert.Contains("New Location: no prior Accepted Orders for this Location", acceptedFirst);
        Assert.Contains($"Unavailable line removed at cut-off: {retiringName} (retired)", acceptedFirst);
        Assert.Contains($"Oversold: {runOutName} is oversold by 3 across Run-out Orders", acceptedFirst);
        AssertReadOnly(acceptedFirst);

        // Second order is no longer a New Location because the first was Accepted.
        string secondPage = await ReadAsync(headOffice, $"/head-office/orders/{secondOrder}");
        Assert.DoesNotContain("New Location:", secondPage);
        Assert.Contains($"Oversold: {runOutName} is oversold by 3 across Run-out Orders", secondPage);

        // Cancelling the second order clears the Oversold annotation live on the first order.
        using HttpClient repApi = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.OK,
            repApi.PostAsync($"/api/v1/staff/rep/locations/{location}/orders/{secondOrder}/cancellation", null));
        Assert.DoesNotContain("Oversold:", await ReadAsync(headOffice, $"/head-office/orders/{firstOrder}"));
    }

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

    private static async Task<string> RedirectAsync(Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }

    private async Task<int> StartDraftAsync(StaffSite.Account rep, int location, Guid product, decimal quantity)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        DraftOrderResult result = await scope.ServiceProvider.GetRequiredService<DraftOrderStore>()
            .StartAsync(location, rep.Subject, Guid.NewGuid(), new OrderEntry(product, quantity));
        return result.OrderId!.Value;
    }

    private async Task SubmitDraftAsync(StaffSite.Account rep, int location, int order, Guid product, decimal quantity)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        DraftOrderResult result = await scope.ServiceProvider.GetRequiredService<DraftOrderStore>()
            .SubmitAsync(location, rep.Subject, order, [new ReviewedLine(product, quantity, 1m)]);
        Assert.Equal(DraftOrderStatus.Done, result.Status);
    }

    private async Task<int> SubmitOrderAsync(
        StaffSite.Account rep, int location, bool isFlagged, string? flagNote,
        params (Guid ProductId, decimal Quantity)[] lines)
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
            SubmittedAtUtc = now,
            IsFlagged = isFlagged,
            FlagNote = flagNote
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

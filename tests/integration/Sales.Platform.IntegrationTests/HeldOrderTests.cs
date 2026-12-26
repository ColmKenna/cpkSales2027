using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class HeldOrderTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_HoldPendingOrderHideInternalNoteFromRepAndBlockEditsAndCutOff()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync($"HOLD-{Guid.NewGuid():N}"[..14]));
        int order = await SubmitOrderAsync(rep, location, product, 2m);

        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient repBrowser = site.Browser(rep);
        using HttpClient repApi = site.Api(rep);

        string hoPage = $"/head-office/orders/{order}";
        string form = await ReadAsync(headOffice, hoPage);
        Assert.Contains("Hold or Reject", form);
        Assert.DoesNotContain("Accept Order", form);

        // Hold with internal note.
        Assert.Equal(hoPage, await RedirectAsync(PostAsync(
            headOffice, $"{hoPage}?handler=Hold", form, ("Revision", "0"), ("HoldNote", "Credit limit query"))));
        string held = await ReadAsync(headOffice, hoPage);
        Assert.Contains("<h2>Held</h2>", held);
        Assert.Contains("Credit limit query", held);
        Assert.Contains("Release or Reject", held);
        Assert.Contains($"href=\"{hoPage}\"", await ReadAsync(headOffice, "/head-office/orders?state=Held"));
        Assert.Contains($"Order {order}", await ReadAsync(headOffice, "/head-office/worklist"));

        // Move past cut-off and run acceptance — Held order must NOT auto-accept.
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            DateTimeOffset yesterday = DateTimeOffset.UtcNow.AddDays(-1);
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationOrders
                .Where(o => o.Id == order)
                .ExecuteUpdateAsync(o => o.SetProperty(x => x.SubmittedAtUtc, yesterday));
            Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<OrderAcceptanceStore>().AcceptDueAsync());
        }

        // Rep sees "On hold — we'll be in touch", NEVER the internal note, and cannot edit or cancel.
        string repDetailsPath = $"/rep/locations/{location}/orders/{order}/details";
        string repDetails = await ReadAsync(repBrowser, repDetailsPath);
        Assert.Contains("<h2>Held</h2>", repDetails);
        Assert.Contains("On hold — we'll be in touch", repDetails);
        Assert.DoesNotContain("Credit limit query", repDetails);
        Assert.DoesNotContain("Edit or cancel Order", repDetails);

        string repJson = await repApi.GetStringAsync($"/api/v1/staff{repDetailsPath}");
        Assert.DoesNotContain("Credit limit query", repJson);
        Assert.DoesNotContain("holdNote", repJson, StringComparison.OrdinalIgnoreCase);

        using HttpResponseMessage editRedirect = await repBrowser.GetAsync($"/rep/locations/{location}/orders/{order}");
        Assert.Equal(HttpStatusCode.Redirect, editRedirect.StatusCode);
        Assert.Equal(repDetailsPath, editRedirect.Headers.Location?.OriginalString);
        await AssertStatusAsync(HttpStatusCode.Conflict,
            repApi.PostAsync($"/api/v1/staff/rep/locations/{location}/orders/{order}/cancellation", null));
    }

    [Fact]
    public async Task Should_ListOldestHeldFirst_ReleaseConvertsProspect_AndRejectLeavesProspectWithReason()
    {
        (_, int elsewhere) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync($"QUEUE-{Guid.NewGuid():N}"[..15]));
        StaffSite.Account rep = site.CreateAccount([StaffRoles.Rep]);
        rep.Name = "Aoife Byrne";
        using HttpClient hoApi = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient repBrowser = site.Browser(rep);

        (int firstProspect, int firstLoc, int firstOrder) = await CreateProspectOrderAsync(rep, elsewhere, "Alpha Vet", product);
        (int secondProspect, int secondLoc, int secondOrder) = await CreateProspectOrderAsync(rep, elsewhere, "Beta Chemist", product);

        // Hold both, with first held earlier than second.
        await AssertStatusAsync(HttpStatusCode.OK,
            hoApi.PostAsJsonAsync($"/api/v1/staff/head-office/orders/{firstOrder}/hold", new { revision = 0, note = "Oldest hold" }));
        await AssertStatusAsync(HttpStatusCode.OK,
            hoApi.PostAsJsonAsync($"/api/v1/staff/head-office/orders/{secondOrder}/hold", new { revision = 0, note = "Newer hold" }));
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            await db.LocationOrders.Where(o => o.Id == firstOrder)
                .ExecuteUpdateAsync(o => o.SetProperty(x => x.HeldAtUtc, DateTimeOffset.UtcNow.AddHours(-2)));
        }

        string queuePage = await ReadAsync(headOffice, "/head-office/held-orders");
        Assert.True(queuePage.IndexOf($"id=\"held-{firstOrder}\"", StringComparison.Ordinal) <
                    queuePage.IndexOf($"id=\"held-{secondOrder}\"", StringComparison.Ordinal));
        Assert.Contains("Oldest hold", queuePage);
        Assert.Contains("Prospect — accepting converts to customer", queuePage);

        // Release first Prospect order from H-06 -> immediately Accepted and converts Prospect -> Customer.
        Assert.Equal("/head-office/held-orders", await RedirectAsync(PostAsync(
            headOffice, "/head-office/held-orders?handler=Release", queuePage,
            ("orderId", $"{firstOrder}"), ("revision", "1"))));
        string firstAccepted = await ReadAsync(headOffice, $"/head-office/orders/{firstOrder}");
        Assert.Contains("<h2>Accepted</h2>", firstAccepted);
        Assert.Contains("First Order: accepting it made this Prospect a customer.", firstAccepted);
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            Assert.NotNull(await db.Prospects.Where(p => p.Id == firstProspect).Select(p => p.ConvertedAtUtc).SingleAsync());
        }

        // Reject second Prospect order from H-06 -> Rejected with reason shown, Prospect stays a Prospect.
        string afterRelease = await ReadAsync(headOffice, "/head-office/held-orders");
        Assert.Equal("/head-office/held-orders", await RedirectAsync(PostAsync(
            headOffice, "/head-office/held-orders?handler=Reject", afterRelease,
            ("orderId", $"{secondOrder}"), ("revision", "1"), ("reason", "Credit limit exceeded"))));
        string repRejected = await ReadAsync(repBrowser, $"/rep/locations/{secondLoc}/orders/{secondOrder}/details");
        Assert.Contains("<h2>Rejected</h2>", repRejected);
        Assert.Contains("Credit limit exceeded", repRejected);
        Assert.Contains("This is still a Prospect.", repRejected);
        Assert.Contains("Credit limit exceeded", await ReadAsync(headOffice, "/head-office/orders?state=Rejected"));
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            Assert.Null(await db.Prospects.Where(p => p.Id == secondProspect).Select(p => p.ConvertedAtUtc).SingleAsync());
        }
        Assert.Contains("A customer since", await ReadAsync(repBrowser, $"/rep/prospects/{firstProspect}"));
        Assert.DoesNotContain("A customer since", await ReadAsync(repBrowser, $"/rep/prospects/{secondProspect}"));
        Assert.Contains("Order", await ReadAsync(repBrowser, $"/rep/locations/{firstLoc}/orders/{firstOrder}/details"));
    }

    [Fact]
    public async Task Should_RejectPendingOrderDirectly_AndEnforceValidationAndRoles()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = Assert.Single(await site.AddProductsAsync($"REJ-{Guid.NewGuid():N}"[..13]));
        int order = await SubmitOrderAsync(rep, location, product, 1m);

        using HttpClient anonymous = site.Api();
        using HttpClient manager = site.Api(site.CreateAccount([StaffRoles.Manager]));
        using HttpClient repApi = site.Api(rep);
        using HttpClient hoApi = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient headOffice = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));

        await AssertStatusAsync(HttpStatusCode.Unauthorized, anonymous.GetAsync("/api/v1/staff/head-office/orders/held"));
        await AssertStatusAsync(HttpStatusCode.Forbidden, manager.PostAsJsonAsync(
            $"/api/v1/staff/head-office/orders/{order}/hold", new { revision = 0, note = "No" }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, repApi.PostAsJsonAsync(
            $"/api/v1/staff/head-office/orders/{order}/rejection", new { revision = 0, reason = "No" }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, hoApi.PostAsJsonAsync(
            $"/api/v1/staff/head-office/orders/{order}/hold", new { revision = 0, note = "   " }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, hoApi.PostAsJsonAsync(
            $"/api/v1/staff/head-office/orders/{order}/rejection",
            new { revision = 0, reason = new string('r', CallLimits.MaxRejectionReasonLength + 1) }));
        await AssertStatusAsync(HttpStatusCode.Conflict, hoApi.PostAsJsonAsync(
            $"/api/v1/staff/head-office/orders/{order}/rejection", new { revision = 9, reason = "Stale" }));

        string hoPage = $"/head-office/orders/{order}";
        string form = await ReadAsync(headOffice, hoPage);
        Assert.Equal(hoPage, await RedirectAsync(PostAsync(
            headOffice, $"{hoPage}?handler=Reject", form, ("Revision", "0"), ("RejectionReason", "Duplicate order"))));
        string rejected = await ReadAsync(headOffice, hoPage);
        Assert.Contains("<h2>Rejected</h2>", rejected);
        Assert.Contains("Duplicate order", rejected);
        string main = rejected[rejected.IndexOf("<main", StringComparison.Ordinal)..rejected.IndexOf("</main>", StringComparison.Ordinal)];
        Assert.DoesNotContain("<form", main);
    }

    private static async Task<string> RedirectAsync(Task<HttpResponseMessage> request)
    {
        using HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location!.OriginalString;
    }

    private async Task<int> SubmitOrderAsync(StaffSite.Account rep, int location, Guid product, decimal quantity)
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
            Lines =
            [
                new LocationOrderLine { ProductId = product, Quantity = quantity, Unit = UnitOfMeasure.Each, UnitPrice = 1m }
            ]
        };
        db.LocationOrders.Add(order);
        await db.SaveChangesAsync();
        return order.Id;
    }

    private async Task<(int ProspectId, int LocationId, int OrderId)> CreateProspectOrderAsync(
        StaffSite.Account rep, int referenceLocation, string name, Guid product)
    {
        int townId;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            townId = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Locations
                .Where(l => l.Id == referenceLocation).Select(l => l.TownId).SingleAsync();

        using HttpClient api = site.Api(rep);
        using HttpResponseMessage created = await api.PostAsJsonAsync("/api/v1/staff/rep/prospects", new
        {
            submissionId = Guid.NewGuid(), name, townId, susceptibility = "High"
        });
        created.EnsureSuccessStatusCode();
        int prospectId = (await created.Content.ReadFromJsonAsync<ProspectSummary>())!.Id;

        using HttpResponseMessage opened = await api.PostAsJsonAsync($"/api/v1/staff/rep/prospects/{prospectId}/location", new { });
        opened.EnsureSuccessStatusCode();
        int locationId = (await opened.Content.ReadFromJsonAsync<Opened>())!.LocationId;
        int orderId = await SubmitOrderAsync(rep, locationId, product, 1m);
        return (prospectId, locationId, orderId);
    }

    private sealed record Opened(int LocationId);
}

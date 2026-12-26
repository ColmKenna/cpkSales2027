using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class PermanentClosureTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_StopNewWorkUntilItIsReopened_When_HeadOfficeClosesTheLocation()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        Guid product = (await site.AddProductsAsync("Closing gauze"))[0];
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient browser = site.Browser(rep);
        using HttpClient api = site.Api(rep);
        string page = await FindPageAsync(location), hub = $"/rep/locations/{location}";
        int pending = await StartOrderAsync(api, location, product), draft = await StartOrderAsync(api, location, product);
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            $"/api/v1/staff{hub}/orders/{pending}/submission",
            new { lines = new[] { new { productId = product, quantity = 1, unitPrice = 1m } } }));
        (string, string)[] call =
            [("SubmissionId", $"{Guid.NewGuid()}"), ("Channel", "Phone"), ("PitchNotes", "Showed the spring range")];
        string openCall = await ReadAsync(browser, $"{hub}/calls/new");

        // Asking changes nothing yet.
        Assert.Contains($"{page}?closing=true", (await ReadAsync(office, page)).Replace("True", "true"));
        string question = await ReadAsync(office, $"{page}?closing=true");
        Assert.Contains("Close Murphy's Pharmacy for good?", question);
        Assert.Contains("1 Draft Order can't be submitted.", question);
        Assert.Contains("1 Pending Order continues normally.", question);
        Assert.Contains("New Order", await ReadAsync(browser, hub));

        string closed = await SendAsync(office, page, "CloseLocation", question);
        Assert.Contains("The location is closed for good.", closed);
        Assert.Contains("<strong>Closed for good since ", closed);
        Assert.DoesNotContain("Temporary closure", closed);
        Assert.DoesNotContain("Close this location", closed);
        Assert.Contains("Murphy's Pharmacy (closed)", await ReadAsync(office, page[..page.LastIndexOf("/locations", StringComparison.Ordinal)]));

        string seen = await ReadAsync(browser, hub);
        Assert.Contains("<strong>Closed for good since ", seen);
        Assert.DoesNotContain("New Order", seen);
        Assert.DoesNotContain("Record Call", seen);
        Assert.DoesNotContain("Temporary closure", seen);
        Assert.Contains($@"aria-label=""Delete Order {draft}""", seen);
        Assert.Contains($@"aria-label=""Edit Order {pending}""", seen);
        Assert.Contains("<strong>Murphy's Pharmacy (closed)</strong>", await ReadAsync(browser, "/rep/locations?search=pharmacy"));

        // A form that was open already is refused, and what the rep entered stays.
        string refused = await PostPageAsync(browser, $"{hub}/calls/new", openCall, call);
        Assert.Contains("Head Office closed this Location, so you cannot record a Call here.", refused);
        Assert.Contains("Showed the spring range", refused);
        Assert.Contains("The Location is closed for good, so you can't submit the Order.",
            await ReadAsync(browser, $"{hub}/orders/{draft}?tab=review"));
        Assert.Contains("This Order is Pending.", await ReadAsync(browser, $"{hub}/orders/{pending}?tab=review"));
        await AssertRedirectAsync(browser, $"{hub}/orders", hub);
        await AssertRedirectAsync(browser, $"{hub}/calls/new", hub);
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync(
            $"/api/v1/staff{hub}/orders/{draft}/submission",
            new { lines = new[] { new { productId = product, quantity = 1, unitPrice = 1m } } }));

        string reopened = await SendAsync(office, page, "ReopenLocation", closed);
        Assert.Contains("The location is active again.", reopened);
        Assert.DoesNotContain("Closed for good since", reopened);
        Assert.Contains("New Order", await ReadAsync(browser, hub));
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            $"/api/v1/staff{hub}/orders/{draft}/submission",
            new { lines = new[] { new { productId = product, quantity = 1, unitPrice = 1m } } }));
    }

    [Fact]
    public async Task Should_SayWhyNothingWasSaved_When_ATemporaryClosureIsSentForAClosedLocation()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        using HttpClient office = site.Browser(site.CreateAccount([StaffRoles.HeadOffice]));
        using HttpClient browser = site.Browser(rep);
        string page = await FindPageAsync(location), hub = $"/rep/locations/{location}";
        string officeForm = await ReadAsync(office, page), repForm = await ReadAsync(browser, hub);
        await SendAsync(office, page, "CloseLocation", officeForm);
        string today = new BusinessCalendar(TimeProvider.System).Today.ToString("yyyy-MM-dd");

        foreach ((HttpClient reader, string path, string form) in new[] { (office, page, officeForm), (browser, hub, repForm) })
            Assert.Contains(
                "This Location was closed for good while you had this page open, so nothing was saved.",
                await PostPageAsync(reader, $"{path}?handler=Closure", form, ("StartsOn", today), ("EndsOn", today)));
    }

    [Fact]
    public async Task Should_RefuseTheCaller_When_TheyMayNotCloseTheLocation()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        string path = $"/api/v1/staff{await FindPageAsync(location)}/permanent-closure";
        using HttpClient api = site.Api(rep);
        using HttpClient office = site.Api(site.CreateAccount([StaffRoles.HeadOffice]));

        await AssertStatusAsync(HttpStatusCode.Forbidden, api.PutAsJsonAsync(path, new { isClosed = true }));
        await AssertStatusAsync(HttpStatusCode.Forbidden, api.GetAsync(path));
        await AssertStatusAsync(HttpStatusCode.BadRequest, office.PutAsJsonAsync(path, new { }));
        await AssertStatusAsync(HttpStatusCode.NotFound, office.PutAsJsonAsync(
            $"/api/v1/staff/head-office/customers/{int.MaxValue}/locations/{location}/permanent-closure",
            new { isClosed = true }));
        await AssertStatusAsync(HttpStatusCode.OK, office.GetAsync(path));
    }

    private sealed record StartedOrder(int Id);

    private static async Task<int> StartOrderAsync(HttpClient api, int location, Guid product)
    {
        using HttpResponseMessage response = await api.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/orders",
            new { submissionId = Guid.NewGuid(), productId = product, quantity = 1 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<StartedOrder>())!.Id;
    }

    private static async Task AssertRedirectAsync(HttpClient browser, string path, string expected)
    {
        using HttpResponseMessage response = await browser.GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(expected, response.Headers.Location?.OriginalString);
    }

    private static async Task<string> SendAsync(HttpClient office, string page, string handler, string html)
    {
        using (HttpResponseMessage response = await PostAsync(office, $"{page}?handler={handler}", html))
        {
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal(page, response.Headers.Location?.OriginalString);
        }

        return await ReadAsync(office, page);
    }

    private async Task<string> FindPageAsync(int location)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        int customer = await db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
        return $"/head-office/customers/{customer}/locations/{location}";
    }
}

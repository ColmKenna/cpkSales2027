using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class BuyerLocationTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task RechecksAccessibleLocationsForEverySelection()
    {
        var (_, master) = await site.AddRepAsync();
        await using var scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var head = await db.Locations.SingleAsync(l => l.Id == master);
        int buyer = (await new ContactStore(db).AddAsync(head.CustomerId, master, "Mary")).Contact!.Id;
        var now = DateTimeOffset.UtcNow;
        var account = new CustomerAccess
        {
            ContactId = buyer, LocationId = master, Email = "buyer@example.org",
            RequestedBy = "manager", RequestedAtUtc = now, EmailSent = true
        };
        var parts = OrderingInvitations.Prepare(account, now).Split("#code=");
        db.CustomerAccesses.Add(account);
        await db.SaveChangesAsync();
        using var browser = site.Browser();
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, parts[0], await ReadAsync(browser, parts[0]),
            ("Code", parts[1]), ("operation", "accept"), ("password", "A sufficiently long password")));
        string single = await ReadAsync(browser, "/customer");
        Assert.Contains("Usual products", single);
        Assert.DoesNotContain("My locations", single);

        Location Add(string name, int? parent) => db.Locations.Add(new Location
        {
            CustomerId = head.CustomerId, Name = name, NormalizedName = name.ToUpperInvariant(),
            TownId = head.TownId, MasterLocationId = parent
        }).Entity;
        var branches = Enumerable.Range(1, 12).Select(i => Add($"Shop {i}", master)).ToArray();
        var closed = Add("Former branch", master);
        var unrelated = Add("Unlinked shop", null);
        await db.SaveChangesAsync();
        var today = BusinessCalendar.DayOf(now);
        db.PermanentClosures.Add(new PermanentClosure { LocationId = closed.Id, ClosedById = "office", ClosedAtUtc = now });
        db.TemporaryClosures.Add(new TemporaryClosure
        {
            LocationId = branches[0].Id, StartsOn = today.AddDays(-1), EndsOn = today.AddDays(1),
            ChangedAtUtc = now, ChangedById = "office"
        });
        await db.SaveChangesAsync();

        string picker = await ReadAsync(browser, "/customer");
        Assert.Contains("12 branches", picker);
        Assert.Contains("Temporarily closed through", picker);
        Assert.DoesNotContain("Former branch", picker);
        Assert.DoesNotContain("Unlinked shop", picker);
        string chosen = await ReadAsync(browser, $"/customer?locationId={branches[0].Id}");
        Assert.Contains("Usual products", chosen);
        Assert.Contains("Shop 1", chosen);
        string chain = await ReadAsync(browser, $"/customer?chainId={master}&Branches={branches[0].Id}&Branches={branches[1].Id}");
        Assert.Contains("Branches selected · 2", chain);
        Assert.Contains("Shop 12", chain);
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"/customer?locationId={closed.Id}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"/customer?locationId={unrelated.Id}"));
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"/customer?chainId={master}&Branches={unrelated.Id}"));
        db.LocationContacts.Remove(await db.LocationContacts.SingleAsync(l => l.ContactId == buyer));
        await db.SaveChangesAsync();
        string empty = await ReadAsync(browser, "/customer");
        Assert.Contains("No locations are available", empty);
        await AssertStatusAsync(HttpStatusCode.NotFound, browser.GetAsync($"/customer?locationId={branches[0].Id}"));
    }
}

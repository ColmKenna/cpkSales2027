using Microsoft.EntityFrameworkCore;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

internal static class BuyerSetup
{
    internal static async Task<int> InviteBuyerAsync(this HttpClient browser, OrderingDbContext db, int location,
        string name = "Mary")
    {
        int customer = await db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
        int buyer = (await new ContactStore(db).AddAsync(customer, location, name)).Contact!.Id;
        var now = DateTimeOffset.UtcNow;
        var account = new CustomerAccess
        {
            ContactId = buyer, LocationId = location, Email = "buyer@example.org",
            RequestedBy = "manager", RequestedAtUtc = now, EmailSent = true
        };
        var parts = OrderingInvitations.Prepare(account, now).Split("#code=");
        db.CustomerAccesses.Add(account);
        await db.SaveChangesAsync();
        await AssertStatusAsync(System.Net.HttpStatusCode.Redirect, PostAsync(browser, parts[0], await ReadAsync(browser, parts[0]),
            ("Code", parts[1]), ("operation", "accept"), ("password", "A sufficiently long password")));
        return buyer;
    }
}

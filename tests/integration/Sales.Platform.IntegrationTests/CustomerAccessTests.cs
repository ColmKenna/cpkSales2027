using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

public sealed class CustomerAccessTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyManagerCanInviteDirectly(bool direct)
    {
        var (rep, location) = await site.AddRepAsync();
        var manager = site.CreateAccount([StaffRoles.Manager]);
        await using var scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        int customer = await db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
        var contact = await scope.ServiceProvider.GetRequiredService<ContactStore>().AddAsync(customer, location, "Mary");
        int id = contact.Contact!.Id;
        string email = $"buyer{id}@example.org";
        string role = direct ? "manager" : "rep";
        string path = $"/{role}/locations/{location}/online-ordering";
        using var browser = site.Browser(direct ? manager : rep);
        string source = direct ? $"/manager/territories/location/{location}/coverage" : $"/rep/locations/{location}";
        string hub = await ReadAsync(browser, source);
        Assert.Contains(direct ? path : $"{path}#contact-{id}", hub);
        string form = await ReadAsync(browser, path);
        Assert.Contains("Mary", form);
        using var outsider = site.Api(site.CreateAccount([StaffRoles.Rep]));
        await AssertStatusAsync(direct ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound,
            outsider.PostAsJsonAsync("/api/v1/staff" + path, new { contactId = id, email }));
        string refused = await PostPageAsync(browser, path, form, ("contactId", id.ToString()), ("email", "mary"));
        Assert.Contains(@"id=""setup-problem"">Enter one valid email address.", refused);
        Assert.Matches($@"<input id=""email-{id}""[^>]* aria-describedby=""setup-problem"" aria-invalid=""true""", refused);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(browser, path, form,
            ("contactId", id.ToString()), ("email", email)));
        Assert.True(site.Mail.Messages.TryDequeue(out var message));
        var account = await db.CustomerAccesses.AsNoTracking().SingleAsync(a => a.ContactId == id);
        Assert.True(account.EmailSent);
        using var api = site.Api(manager);
        await AssertStatusAsync(HttpStatusCode.Conflict,
            api.PostAsJsonAsync($"/api/v1/staff/manager/locations/{location}/online-ordering", new { contactId = id, email }));
        Assert.Empty(site.Mail.Messages);
        if (direct)
        {
            Assert.Equal(AccessState.Invited, account.State);
            Assert.Equal(email, message.Recipient);
            Assert.StartsWith($"/customer/invitation/{id}#code=", message.Path);
            Assert.Equal(account.InvitationHash, OrderingInvitations.Hash(message.Path.Split("#code=")[1]));
            return;
        }

        Assert.Null(message.Recipient);
        Assert.Equal(AccessState.Pending, account.State);
        using var reviewer = site.Browser(manager);
        string queue = await ReadAsync(reviewer, message.Path);
        Assert.Contains(email, queue);
        await AssertStatusAsync(HttpStatusCode.Redirect, PostAsync(reviewer, message.Path + "?handler=Decline", queue,
            ("contactId", id.ToString()), ("revision", account.Revision.ToString()), ("reason", "Verify the address")));
        string home = await ReadAsync(browser, "/rep/home");
        Assert.Contains("Verify the address", home);
        Assert.DoesNotContain(email, home);
        Assert.DoesNotContain(email, await ReadAsync(reviewer, message.Path));
    }
}

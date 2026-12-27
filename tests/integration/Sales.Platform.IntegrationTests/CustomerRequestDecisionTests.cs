using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using static Sales.Platform.IntegrationTests.StaffForms;

namespace Sales.Platform.IntegrationTests;

/// <summary>HO-006b: a Sales Manager approves or declines the online ordering account that a rep requested.</summary>
public sealed class CustomerRequestDecisionTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Queue = "/manager/online-ordering";
    private const string Api = "/api/v1/staff/manager/online-ordering";

    private sealed record Request(StaffSite.Account Rep, StaffSite.Account Manager, int Location, int Customer, int Contact)
    {
        public string Name => $"Mary {Contact}";
        public string Email => $"buyer{Contact}@example.org";
    }

    [Fact]
    public async Task ApprovingSendsAnInvitationThatWorks()
    {
        Request request = await RequestAsync();
        using HttpClient manager = site.Browser(request.Manager);
        string queue = await ReadAsync(manager, Queue);
        Assert.Contains(request.Name, queue);
        Assert.Contains("Requested by", queue);

        await AssertStatusAsync(HttpStatusCode.Redirect, DecideAsync(manager, "Approve", queue, request));

        Assert.True(site.Mail.Messages.TryDequeue(out var invitation));
        Assert.Equal(request.Email, invitation.Recipient);
        string[] link = invitation.Path.Split("#code=");
        using HttpClient buyer = site.Browser();
        Assert.Contains("Create a password",
            await PostPageAsync(buyer, link[0], await ReadAsync(buyer, link[0]), ("Code", link[1])));
        queue = await ReadAsync(manager, Queue);
        Assert.Contains("The invitation is sent", queue);
        Assert.DoesNotContain(request.Name, queue);
        using HttpClient rep = site.Browser(request.Rep);
        Assert.DoesNotContain(request.Name, await ReadAsync(rep, "/rep/home"));
    }

    [Fact]
    public async Task DecliningNeedsAReasonAndTheRepCanAskAgain()
    {
        Request request = await RequestAsync();
        using HttpClient manager = site.Browser(request.Manager);
        string queue = await ReadAsync(manager, Queue);
        foreach (string reason in new[] { "  ", new string('x', 201) })
            Assert.Contains("Enter a reason of up to 200 characters", await PostPageAsync(manager, Queue + "?handler=Decline",
                queue, [.. Fields(request, await RevisionAsync(request)), ("reason", reason)]));
        Assert.Equal(AccessState.Pending, (await AccountAsync(request)).State);

        await AssertStatusAsync(HttpStatusCode.Redirect,
            DecideAsync(manager, "Decline", queue, request, ("reason", " Ask for the shop's own address ")));

        Assert.Empty(site.Mail.Messages);
        Assert.DoesNotContain(request.Name, await ReadAsync(manager, Queue));
        using HttpClient rep = site.Browser(request.Rep);
        string home = await ReadAsync(rep, "/rep/home");
        Assert.Contains("Declined — Ask for the shop's own address", home);
        Assert.Contains("<summary>1 declined</summary>", home);
        string again = $"/rep/locations/{request.Location}/online-ordering";
        Assert.Contains($"{again}#contact-{request.Contact}", home);
        Assert.Contains($"id=\"contact-{request.Contact}\"", await ReadAsync(rep, again));

        await SetUpAsync(request);
        home = await ReadAsync(rep, "/rep/home");
        Assert.Contains("Awaiting approval", home);
        Assert.Contains("<summary>1 awaiting approval</summary>", home);
        Assert.DoesNotContain("Request again", home);
        Assert.Contains(request.Name, await ReadAsync(manager, Queue));
    }

    [Fact]
    public async Task TheLocationShowsHowFarTheAccountIs()
    {
        Request request = await RequestAsync();
        string hub = $"/rep/locations/{request.Location}";
        string setUp = $"{hub}/online-ordering#contact-{request.Contact}";
        using HttpClient manager = site.Browser(request.Manager);
        using HttpClient rep = site.Browser(request.Rep);
        string page = await ReadAsync(rep, hub);
        Assert.Contains(request.Name, page);
        Assert.Contains("Awaiting approval", page);
        Assert.DoesNotContain(setUp, page);

        await AssertStatusAsync(HttpStatusCode.Redirect, DecideAsync(
            manager, "Decline", await ReadAsync(manager, Queue), request, ("reason", "Wrong address")));
        page = await ReadAsync(rep, hub);
        Assert.Contains("Declined — Wrong address", page);
        Assert.Contains("Request again", page);
        Assert.Contains(setUp, page);

        await SetUpAsync(request);
        await AssertStatusAsync(HttpStatusCode.Redirect,
            DecideAsync(manager, "Approve", await ReadAsync(manager, Queue), request));
        Assert.True(site.Mail.Messages.TryDequeue(out _));
        page = await ReadAsync(rep, hub);
        Assert.Contains("Invited, but not signed in yet", page);
        Assert.Contains("The invitation expires on", page);
        Assert.DoesNotContain(request.Email, page);

        await ChangeAsync(set => set.SetProperty(a => a.RenewalRequested, true));
        page = await ReadAsync(rep, hub);
        string link = $"/rep/home#request-{request.Contact}-name";
        Assert.Contains(link, page);
        Assert.Contains($"id=\"{link.Split('#')[1]}\"", await ReadAsync(rep, "/rep/home"));

        await ChangeAsync(set => set
            .SetProperty(a => a.RenewalRequested, false).SetProperty(a => a.State, AccessState.Active));
        Assert.Contains("Online ordering: <strong>Active</strong>", await ReadAsync(rep, hub));

        async Task ChangeAsync(Action<Microsoft.EntityFrameworkCore.Query.UpdateSettersBuilder<CustomerAccess>> change)
        {
            await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CustomerAccesses
                .Where(a => a.ContactId == request.Contact).ExecuteUpdateAsync(change);
        }
    }

    [Fact]
    public async Task AFailedInvitationStaysInTheQueueUntilItIsSentOrDeclined()
    {
        Request request = await RequestAsync();
        using HttpClient manager = site.Browser(request.Manager);
        using HttpClient rep = site.Browser(request.Rep);
        site.Mail.IsDown = true;
        try
        {
            await AssertStatusAsync(HttpStatusCode.Redirect,
                DecideAsync(manager, "Approve", await ReadAsync(manager, Queue), request));
        }
        finally { site.Mail.IsDown = false; }

        // Another manager can go on with it.
        using HttpClient other = site.Browser(site.CreateAccount([StaffRoles.Manager]));
        string queue = await ReadAsync(other, Queue);
        Assert.Contains("Send invitation again", queue);
        Assert.Contains("could not be sent", await ReadAsync(manager, Queue));
        Assert.Contains("Awaiting approval", await ReadAsync(rep, "/rep/home"));

        await AssertStatusAsync(HttpStatusCode.Redirect, DecideAsync(other, "Approve", queue, request));
        Assert.True(site.Mail.Messages.TryDequeue(out var invitation));
        Assert.Equal(request.Email, invitation.Recipient);
        Assert.DoesNotContain(request.Name, await ReadAsync(other, Queue));

        // It is with the customer now, so it can't be declined.
        using HttpClient api = site.Api(request.Manager);
        await AssertStatusAsync(HttpStatusCode.Conflict, api.PostAsJsonAsync($"{Api}/{request.Contact}/decline",
            new { revision = await RevisionAsync(request), reason = "Too late" }));
    }

    [Fact]
    public async Task ADecisionOnAnOutdatedPageSavesNothing()
    {
        Request request = await RequestAsync();
        using HttpClient manager = site.Browser(request.Manager);
        string queue = await ReadAsync(manager, Queue);
        int seen = await RevisionAsync(request);
        await AssertStatusAsync(HttpStatusCode.Redirect, DecideAsync(manager, "Decline", queue, request, ("reason", "Wrong address")));
        await SetUpAsync(request, "other@example.org");

        await AssertStatusAsync(HttpStatusCode.Redirect,
            PostAsync(manager, Queue + "?handler=Approve", queue, Fields(request, seen)));

        Assert.Empty(site.Mail.Messages);
        Assert.Equal(AccessState.Pending, (await AccountAsync(request)).State);
        Assert.Contains("nothing was saved", await ReadAsync(manager, Queue));
    }

    [Fact]
    public async Task AContactWhoLeftTheLocationCanOnlyBeDeclined()
    {
        Request request = await RequestAsync();
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().LocationContacts
                .Where(l => l.ContactId == request.Contact).ExecuteDeleteAsync();
        using HttpClient manager = site.Browser(request.Manager);
        string queue = await ReadAsync(manager, Queue);
        Assert.Contains($"{request.Name} is no longer a contact at", queue);

        await AssertStatusAsync(HttpStatusCode.Redirect, DecideAsync(manager, "Approve", queue, request));
        Assert.Empty(site.Mail.Messages);
        await AssertStatusAsync(HttpStatusCode.Redirect, DecideAsync(manager, "Decline", queue, request, ("reason", "Has left")));
        Assert.Equal(AccessState.Declined, (await AccountAsync(request)).State);
        using HttpClient rep = site.Browser(request.Rep);
        string home = await ReadAsync(rep, "/rep/home");
        Assert.Contains("Declined — Has left", home);
        Assert.DoesNotContain("Request again", home);
    }

    [Fact]
    public async Task ARepWhoLostTheLocationSeesTheDeclineButCannotAskAgain()
    {
        Request request = await RequestAsync();
        using HttpClient manager = site.Browser(request.Manager);
        await AssertStatusAsync(HttpStatusCode.Redirect, DecideAsync(
            manager, "Decline", await ReadAsync(manager, Queue), request, ("reason", "Wrong address")));
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().TerritoryAssignments
                .Where(a => a.LocationId == request.Location)
                .ExecuteUpdateAsync(set => set.SetProperty(a => a.EndedAtUtc, DateTimeOffset.UtcNow));

        using HttpClient rep = site.Browser(request.Rep);
        string home = await ReadAsync(rep, "/rep/home");
        Assert.Contains("Declined — Wrong address", home);
        Assert.DoesNotContain("Request again", home);
    }

    [Fact]
    public async Task AnExpiredInvitationIsNotOfferedAgainOnceTheContactLeft()
    {
        Request request = await RequestAsync();
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            await db.CustomerAccesses.Where(a => a.ContactId == request.Contact).ExecuteUpdateAsync(set => set
                .SetProperty(a => a.State, AccessState.Invited).SetProperty(a => a.RenewalRequested, true));
            await db.LocationContacts.Where(l => l.ContactId == request.Contact).ExecuteDeleteAsync();
        }

        using HttpClient rep = site.Browser(request.Rep);
        string home = await ReadAsync(rep, "/rep/home");
        Assert.Contains($"{request.Name} is no longer a contact at", home);
        Assert.DoesNotContain("Send new invitation", home);
    }

    [Fact]
    public async Task ARepCannotDecide()
    {
        Request request = await RequestAsync();
        using HttpClient api = site.Api(request.Rep);
        int revision = await RevisionAsync(request);
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            api.PostAsJsonAsync($"{Api}/{request.Contact}/approval", new { revision }));
        await AssertStatusAsync(HttpStatusCode.Forbidden,
            api.PostAsJsonAsync($"{Api}/{request.Contact}/decline", new { revision, reason = "No" }));
        Assert.Equal(AccessState.Pending, (await AccountAsync(request)).State);
    }

    private async Task<Request> RequestAsync()
    {
        var (rep, location) = await site.AddRepAsync();
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        int customer = await db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
        int contact = (await scope.ServiceProvider.GetRequiredService<ContactStore>()
            .AddAsync(customer, location, "Mary")).Contact!.Id;
        await db.Contacts.Where(c => c.Id == contact)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.Name, $"Mary {contact}"));
        var request = new Request(rep, site.CreateAccount([StaffRoles.Manager]), location, customer, contact);
        await SetUpAsync(request);
        return request;
    }

    /// <summary>The rep asks for the account, which emails the managers.</summary>
    private async Task SetUpAsync(Request request, string? email = null)
    {
        using HttpClient api = site.Api(request.Rep);
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{request.Location}/online-ordering",
            new { contactId = request.Contact, email = email ?? request.Email }));
        Assert.True(site.Mail.Messages.TryDequeue(out var message));
        Assert.Null(message.Recipient);
        Assert.Equal(Queue, message.Path);
    }

    private async Task<HttpResponseMessage> DecideAsync(HttpClient manager, string handler, string page, Request request,
        params (string, string)[] more) =>
        await PostAsync(manager, $"{Queue}?handler={handler}", page, [.. Fields(request, await RevisionAsync(request)), .. more]);

    private static (string, string)[] Fields(Request request, int revision) =>
        [("contactId", request.Contact.ToString()), ("revision", revision.ToString())];

    private async Task<int> RevisionAsync(Request request) => (await AccountAsync(request)).Revision;

    private async Task<CustomerAccess> AccountAsync(Request request)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CustomerAccesses.AsNoTracking()
            .SingleAsync(a => a.ContactId == request.Contact);
    }
}

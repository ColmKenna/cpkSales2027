extern alias Tablet;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Tablet::Sales.Tablet.Core.Invitations;
using Tablet::Sales.Tablet.Core.Work;
using static Sales.Platform.IntegrationTests.StaffForms;
using RepSnapshot = Tablet::Sales.Tablet.Core.Day.RepSnapshot;

namespace Sales.Platform.IntegrationTests;

/// <summary>Accounts to order online that a rep asks for on a tablet.</summary>
public sealed class TabletAccountRequestTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_AskTheManagersOnce_When_TheRequestArrivesAgain()
    {
        (StaffSite.Account rep, int location, int contact) = await AddContactAsync();
        RepSnapshot day = await site.DownloadAsync(rep);
        var known = Assert.Single(day.FindLocation(location)!.Contacts!);
        Assert.Equal((contact, "Mary", "None", true), (known.Id, known.Name, known.Status, known.CanSetUp));
        CapturedAccountRequest request = Request(day, location, contact);
        int mails = CountMails();

        // While the mail server is down the tablet keeps the request, and sends it again.
        site.Mail.IsDown = true;
        try
        {
            Assert.NotEqual(UploadStatus.Done, (await site.SendAsync(request, rep)).Status);
        }
        finally
        {
            site.Mail.IsDown = false;
        }

        for (int i = 0; i < 2; i++)
            Assert.Empty((await site.SendAcceptedAsync(request, rep)).Changes);
        Assert.Equal(mails + 1, CountMails());
        CustomerAccess account = await FindAsync(contact);
        Assert.Equal(
            (AccessState.Pending, location, rep.Subject, request.Email),
            (account.State, account.LocationId, account.RequestedBy, account.Email));
        Assert.Equal(
            "AwaitingApproval", Assert.Single((await site.DownloadAsync(rep)).FindLocation(location)!.Contacts!).Status);

        // Once more after a manager declined it doesn't bring it back, but a new request does.
        using HttpClient manager = site.Api(site.CreateAccount(["Sales Manager"]));
        await AssertStatusAsync(HttpStatusCode.OK, manager.PostAsJsonAsync(
            $"/api/v1/staff/manager/online-ordering/{contact}/decline", new { account.Revision, reason = "Wrong address" }));
        Assert.Empty((await site.SendAcceptedAsync(request, rep)).Changes);
        Assert.Equal(AccessState.Declined, (await FindAsync(contact)).State);
        day = await site.DownloadAsync(rep);
        known = Assert.Single(day.FindLocation(location)!.Contacts!);
        Assert.Equal(("Declined", "Wrong address", true), (known.Status, known.DeclineReason, known.CanSetUp));
        Assert.Empty((await site.SendAcceptedAsync(Request(day, location, contact), rep)).Changes);
        Assert.Equal(AccessState.Pending, (await FindAsync(contact)).State);
        Assert.Equal(mails + 2, CountMails());
    }

    [Fact]
    public async Task Should_LeaveTheAccountAlone_When_TheContactHasOneByThen()
    {
        (StaffSite.Account rep, int location, int contact) = await AddContactAsync();
        CapturedAccountRequest request = Request(await site.DownloadAsync(rep), location, contact);
        using HttpClient manager = site.Api(site.CreateAccount(["Sales Manager"]));
        await AssertStatusAsync(HttpStatusCode.OK, manager.PostAsJsonAsync(
            $"/api/v1/staff/manager/locations/{location}/online-ordering", new { contactId = contact, email = "other@example.org" }));
        int mails = CountMails();

        SentWork sent = await site.SendAcceptedAsync(request, rep);

        Assert.Equal(["RequestSettled"], sent.Changes);
        Assert.Contains("had an account", SentWork.Describe("RequestSettled", request.Kind));
        Assert.Equal("other@example.org", (await FindAsync(contact)).Email);
        Assert.Equal(mails, CountMails());
    }

    [Fact]
    public async Task Should_AskTheManagers_When_TheLocationHasAnotherRepByThen()
    {
        (StaffSite.Account rep, int location, int contact) = await AddContactAsync();
        CapturedAccountRequest request = Request(await site.DownloadAsync(rep), location, contact);
        await site.AssignAsync(location, site.CreateAccount(["Field Salesperson"]).Subject);

        Assert.Equal(["LocationReassigned"], (await site.SendAcceptedAsync(request, rep)).Changes);

        Assert.Equal(AccessState.Pending, (await FindAsync(contact)).State);
    }

    [Fact]
    public async Task Should_AskNobody_When_TheContactCantOrderThereByThen()
    {
        (StaffSite.Account rep, int location, int contact) = await AddContactAsync();
        CapturedAccountRequest request = Request(await site.DownloadAsync(rep), location, contact);
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Contacts.Where(c => c.Id == contact)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.IsActive, false));

        SentWork sent = await site.SendAcceptedAsync(request, rep);

        Assert.Equal(["CannotInvite"], sent.Changes);
        Assert.Contains("was not requested", SentWork.Describe("CannotInvite", request.Kind));
        await using AsyncServiceScope after = site.ApiServices.CreateAsyncScope();
        Assert.False(await after.ServiceProvider.GetRequiredService<OrderingDbContext>().CustomerAccesses
            .AnyAsync(account => account.ContactId == contact));
    }

    [Fact]
    public async Task Should_RefuseTheRequest_When_ItIsInvalidOrFromAnotherSnapshot()
    {
        (StaffSite.Account rep, int location, int contact) = await AddContactAsync();
        RepSnapshot day = await site.DownloadAsync(rep);
        RepSnapshot foreign = await site.DownloadAsync((await site.AddRepAsync()).Rep);
        using HttpClient api = site.Api(rep);

        await AssertStatusAsync(HttpStatusCode.BadRequest, SendAsync(day.Id, "nobody"));
        await AssertStatusAsync(HttpStatusCode.BadRequest, SendAsync(foreign.Id, "mary@example.org"));
        await AssertStatusAsync(HttpStatusCode.OK, SendAsync(day.Id, "mary@example.org"));

        Task<HttpResponseMessage> SendAsync(Guid snapshotId, string email) => api.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/captured-account-requests",
            new { captured = new { snapshotId, at = DateTimeOffset.UtcNow }, contactId = contact, email });
    }

    private static CapturedAccountRequest Request(RepSnapshot day, int location, int contact) => new()
    {
        Id = Guid.NewGuid(), RepId = day.RepId, SnapshotId = day.Id, LocationId = location, Location = "Shop", Place = "Town",
        StartedAt = day.TakenAt, SavedAt = DateTimeOffset.UtcNow, ContactId = contact, Name = "Mary",
        Email = $"buyer{contact}@example.org"
    };

    private int CountMails() => site.Mail.Messages.Count(message => message.Recipient is null);

    private async Task<CustomerAccess> FindAsync(int contact)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CustomerAccesses.AsNoTracking()
            .SingleAsync(account => account.ContactId == contact);
    }

    private async Task<(StaffSite.Account Rep, int Location, int Contact)> AddContactAsync()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        int customer = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Locations
            .Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
        return (rep, location, (await scope.ServiceProvider.GetRequiredService<ContactStore>()
            .AddAsync(customer, location, "Mary")).Contact!.Id);
    }
}

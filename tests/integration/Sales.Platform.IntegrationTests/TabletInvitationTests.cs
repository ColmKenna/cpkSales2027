extern alias Tablet;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Tablet::Sales.Tablet.Core.Invitations;
using Tablet::Sales.Tablet.Core.Work;
using static Sales.Platform.IntegrationTests.StaffForms;
using RepSnapshot = Tablet::Sales.Tablet.Core.Day.RepSnapshot;

namespace Sales.Platform.IntegrationTests;

/// <summary>New invitations to order online that a rep approves on a tablet.</summary>
public sealed class TabletInvitationTests(StaffSite site) : IClassFixture<StaffSite>
{
    [Fact]
    public async Task Should_SendOneInvitation_When_TheApprovalArrivesTwice()
    {
        (StaffSite.Account rep, CapturedInvitation approval, string email) = await RequestAsync();

        // While the mail server is down the tablet keeps the approval, and the request stays open.
        site.Mail.IsDown = true;
        try
        {
            Assert.NotEqual(UploadStatus.Done, (await site.SendAsync(approval, rep)).Status);
        }
        finally
        {
            site.Mail.IsDown = false;
        }

        Assert.True(await IsWaitingAsync(approval.ContactId));
        Assert.Empty((await site.SendAcceptedAsync(approval, rep)).Changes);
        Assert.False(await IsWaitingAsync(approval.ContactId));
        Assert.Equal(email, Assert.Single(site.Mail.Messages, message => message.Recipient == email).Recipient);

        SentWork again = await site.SendAcceptedAsync(approval, rep);
        Assert.Equal(["RequestSettled"], again.Changes);
        Assert.NotNull(SentWork.Describe("RequestSettled", approval.Kind));
        Assert.Single(site.Mail.Messages, message => message.Recipient == email);
    }

    [Fact]
    public async Task Should_SendNothing_When_TheLocationHasAnotherRepNow()
    {
        (StaffSite.Account rep, CapturedInvitation approval, string email) = await RequestAsync();
        await site.AssignAsync(approval.LocationId, site.CreateAccount(["Field Salesperson"]).Subject);

        SentWork sent = await site.SendAcceptedAsync(approval, rep);

        Assert.Equal(["CannotInvite"], sent.Changes);
        Assert.NotNull(SentWork.Describe("CannotInvite", approval.Kind));
        Assert.True(await IsWaitingAsync(approval.ContactId));
        Assert.DoesNotContain(site.Mail.Messages, message => message.Recipient == email);

        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.NotFound, api.PostAsJsonAsync(
            "/api/v1/staff/rep/online-ordering/987654/captured-invitations", new { submissionId = Guid.NewGuid() }));
    }

    /// <summary>A customer whose invitation expired asks for another, and the rep approves it on the tablet.</summary>
    private async Task<(StaffSite.Account Rep, CapturedInvitation Approval, string Email)> RequestAsync()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        int contact;
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            int customer = await db.Locations.Where(l => l.Id == location).Select(l => l.CustomerId).SingleAsync();
            contact = (await scope.ServiceProvider.GetRequiredService<ContactStore>()
                .AddAsync(customer, location, "Mary")).Contact!.Id;
        }

        string email = $"buyer{contact}@example.org";
        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.OK, api.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/online-ordering", new { contactId = contact, email }));
        await using (AsyncServiceScope scope = site.ApiServices.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CustomerAccesses
                .Where(a => a.ContactId == contact).ExecuteUpdateAsync(set => set
                    .SetProperty(a => a.State, AccessState.Invited).SetProperty(a => a.RenewalRequested, true));

        RepSnapshot day = await site.DownloadAsync(rep);
        return (rep, new CapturedInvitation
        {
            Id = Guid.NewGuid(), RepId = day.RepId, SnapshotId = day.Id, LocationId = location, Location = "Shop",
            Place = "Town", StartedAt = day.TakenAt, SavedAt = DateTimeOffset.UtcNow, ContactId = contact, Name = "Mary"
        }, email);
    }

    private async Task<bool> IsWaitingAsync(int contact)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().CustomerAccesses
            .Where(a => a.ContactId == contact).Select(a => a.RenewalRequested).SingleAsync();
    }
}

extern alias Tablet;
using System.Net;
using System.Net.Http.Headers;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Visits;
using Tablet::Sales.Tablet.Core.Day;

namespace Sales.Platform.IntegrationTests;

/// <summary>What a rep's tablet downloads, read by the tablet's own code.</summary>
public sealed class TabletSnapshotTests(StaffSite site) : IClassFixture<StaffSite>
{
    private const string Endpoint = "/api/v1/staff/rep/snapshots";

    [Fact]
    public async Task Should_GiveTheTabletTheRepsWholeDay_When_ItDownloads()
    {
        (StaffSite.Account rep, int today) = await site.AddRepAsync();
        int overdue = await AddLocationAsync(today, "Harbour Chemist", rep.Subject);
        int elsewhere = await AddLocationAsync(today, "Not Theirs", null);
        DateOnly date = new BusinessCalendar(TimeProvider.System).Today;
        await AddVisitAsync(today, date.AddDays(-3), date.AddDays(5), date);
        await AddVisitAsync(overdue, date.AddDays(-30), date.AddDays(-2), null);

        await AddMainContactAsync(overdue, "Mary Walsh");

        RepSnapshot first = await DownloadAsync(rep);

        Assert.Equal(rep.Subject, first.RepId);
        Assert.Equal(date, first.Today.Date);
        Assert.Equal(date, DateOnly.FromDateTime(first.TakenAt.DateTime));
        Assert.Equal("Murphy's Pharmacy", Assert.Single(first.Today.Visits).Location);
        Assert.Equal("Rathdrum", Assert.Single(first.Today.Towns).Town.Name);
        Assert.Equal(overdue, Assert.Single(first.Upcoming).LocationId);
        Assert.Equal([overdue, today], first.Locations.Select(location => location.Match.Id));
        Assert.DoesNotContain(first.Locations, location => location.Match.Id == elsewhere);
        Assert.All(first.Locations, location => Assert.Equal("Wicklow", location.Town.County));
        Assert.True(Assert.Single(first.Locations[0].VisitsDue).IsOverdue);
        Assert.Equal("Mary Walsh", first.Locations[0].MainContact!.Name);
        Assert.Null(first.Locations[1].MainContact);

        // What the rep records offline later names the one that they had.
        RepSnapshot second = await DownloadAsync(rep);
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        var saved = await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().RepSnapshots
            .Where(snapshot => snapshot.RepId == rep.Subject)
            .ToDictionaryAsync(snapshot => snapshot.Id, TestContext.Current.CancellationToken);
        Assert.Equal(2, saved.Count);
        Assert.Equal(first.TakenAt, saved[first.Id].TakenAtUtc);
        Assert.Equal(second.TakenAt, saved[second.Id].TakenAtUtc);
    }

    [Fact]
    public async Task Should_FindTheSameLocations_When_SearchingOnTheTabletAndTheWebsite()
    {
        (StaffSite.Account rep, int first) = await site.AddRepAsync();
        await AddLocationAsync(first, "Old Mill Stores", rep.Subject);
        RepSnapshot snapshot = await DownloadAsync(rep);
        using HttpClient browser = site.Browser(rep);

        foreach (string search in new[] { "", "mill", "murphy’s", "RATHDRUM customer", "stores murphy", "nowhere" })
        {
            string page = await browser.GetStringAsync($"/rep/locations?search={Uri.EscapeDataString(search)}");
            Assert.All(snapshot.Locations, location => Assert.Equal(
                page.Contains($"/rep/locations/{location.Match.Id}\"", StringComparison.Ordinal),
                snapshot.Search(search).Contains(location)));
        }
    }

    [Theory]
    [InlineData("Sales Manager")]
    [InlineData("Head Office Administrator")]
    public async Task Should_RefuseTheDownload_When_TheAccountIsNotAReps(string role)
    {
        SnapshotDownload download = await RequestAsync(site.CreateAccount([role]));

        Assert.Equal(DownloadStatus.NotAllowed, download.Status);
    }

    [Fact]
    public async Task Should_AskToSignInAgain_When_ThereIsNoAccount()
    {
        using HttpClient api = site.Api();
        using HttpResponseMessage response = await api.PostAsync(Endpoint, null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Should_CompressOnlyTheSnapshot_When_TheTabletAcceptsIt()
    {
        (StaffSite.Account rep, _) = await site.AddRepAsync();
        using HttpClient api = site.Api(rep);
        api.DefaultRequestHeaders.AcceptEncoding.Add(new StringWithQualityHeaderValue("br"));

        using HttpResponseMessage snapshot = await api.PostAsync(Endpoint, null);
        Assert.Equal("br", Assert.Single(snapshot.Content.Headers.ContentEncoding));
        Assert.Contains("Rathdrum", await CompressionTestHelpers.DecompressAsync(snapshot));

        using HttpResponseMessage home = await api.GetAsync("/api/v1/staff/rep/home");
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.Empty(home.Content.Headers.ContentEncoding);
    }

    private async Task<RepSnapshot> DownloadAsync(StaffSite.Account rep)
    {
        SnapshotDownload download = await RequestAsync(rep);
        Assert.Equal(DownloadStatus.Done, download.Status);
        return SnapshotFiles.Parse(download.Content!, rep.Subject)!;
    }

    private async Task<SnapshotDownload> RequestAsync(StaffSite.Account account)
    {
        using HttpClient http = site.Api();
        var settings = new TabletSettings(
            new Uri("https://identity.test/"), new Uri("https://localhost/"), new Uri("https://website.test/"), string.Empty);
        return await new SnapshotClient(http, settings).DownloadAsync(account.Token);
    }

    private async Task<int> AddLocationAsync(int sibling, string name, string? repId)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Location first = await db.Locations.SingleAsync(location => location.Id == sibling);
        var customers = new CustomerStore(db);
        int added = (await customers.AddLocationAsync(first.CustomerId, name, first.TownId)).Location!.Id;
        if (repId is not null)
            await site.AssignAsync(added, repId);

        return added;
    }

    private async Task AddMainContactAsync(int location, string name)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        Location at = await db.Locations.SingleAsync(row => row.Id == location);
        await new ContactStore(db).AddAsync(at.CustomerId, location, name);
    }

    private async Task AddVisitAsync(int location, DateOnly startsOn, DateOnly endsOn, DateOnly? scheduledOn)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        db.VisitDues.Add(new VisitDue
        {
            LocationId = location, StartsOn = startsOn, EndsOn = endsOn, State = VisitDueState.Open,
            ScheduledOn = scheduledOn
        });
        await db.SaveChangesAsync();
    }
}

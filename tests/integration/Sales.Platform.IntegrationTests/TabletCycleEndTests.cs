extern alias Tablet;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using Tablet::Sales.Tablet.Core.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;
using RepSnapshot = Tablet::Sales.Tablet.Core.Day.RepSnapshot;

namespace Sales.Platform.IntegrationTests;

/// <summary>What a rep decides on a tablet about the visits in their Cycle End Digest.</summary>
public sealed class TabletCycleEndTests(StaffSite site) : IClassFixture<StaffSite>
{
    private static readonly DateOnly Sunday = CycleEndRules.DigestDay(RepTablet.Today);

    [Fact]
    public async Task Should_SettleTheVisitsOnTheWebsite_When_TheRepDecidedOnTheTablet()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        int missed = await AddVisitAsync(shop, 0), kept = await AddVisitAsync(shop, 8);
        RepSnapshot day = await site.DownloadAsync(rep);
        Assert.Equal(Sunday, day.CycleEnd!.Day);
        Assert.Equal([kept, missed], day.CycleEnd.Waiting.Select(visit => visit.Id));
        Assert.Equal([missed], day.CycleEnd.New.Select(visit => visit.Id));

        foreach (int _ in Enumerable.Range(0, 2))
        {
            Assert.Empty((await site.SendAcceptedAsync(Decision(day, shop, missed, "Owner away"), rep)).Changes);
            Assert.Empty((await site.SendAcceptedAsync(Decision(day, shop, kept, null, isMissed: false), rep)).Changes);
        }

        using HttpClient browser = site.Browser(rep);
        string digest = Flat(await ReadAsync(browser, "/rep/cycle-end"));
        Assert.Contains("Nothing to decide", digest);
        Assert.Contains("<strong>Missed</strong>: Owner away</div>", digest);
        Assert.Contains("<strong>Kept overdue</strong></div>", digest);
        RepSnapshot after = await site.DownloadAsync(rep);
        Assert.Empty(after.CycleEnd!.Waiting);
        Assert.Equal([(kept, false, null), (missed, true, "Owner away")],
            after.CycleEnd.Decided.Select(visit => (visit.Id, visit.IsMissed, visit.Reason)));
    }

    [Fact]
    public async Task Should_ChangeNothing_When_TheVisitIsNotTheRepsOrTheRequestIsWrong()
    {
        (StaffSite.Account rep, int shop) = await site.AddRepAsync();
        (StaffSite.Account other, _) = await site.AddRepAsync();
        int visit = await AddVisitAsync(shop, 1);
        RepSnapshot day = await site.DownloadAsync(rep), others = await site.DownloadAsync(other);

        Assert.Equal(400, (await site.SendAsync(Decision(day, shop, visit, null), other)).RefusedWith);
        Assert.Equal(["VisitSettled"], (await site.SendAcceptedAsync(Decision(others, shop, visit, null), other)).Changes);
        Assert.Equal(400, (await site.SendAsync(
            Decision(day, shop, visit, new string('a', CycleEndRules.MaxReasonLength + 1)), rep)).RefusedWith);
        using HttpClient api = site.Api(rep);
        string path = $"/api/v1/staff/rep/cycle-end/visits/{visit}/captured-decisions";
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(path, new { decision = "Missed" }));
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(
            path, new { captured = new { snapshotId = day.Id, at = DateTimeOffset.UtcNow } }));

        Assert.Equal(visit, Assert.Single((await site.DownloadAsync(rep)).CycleEnd!.Waiting).Id);
    }

    private static CapturedDecision Decision(
        RepSnapshot day, int shop, int visit, string? reason, bool isMissed = true) => new()
    {
        Id = Guid.NewGuid(), RepId = day.RepId, SnapshotId = day.Id, LocationId = shop, Location = "Shop", Place = "Town",
        StartedAt = day.TakenAt, SavedAt = DateTimeOffset.UtcNow, VisitId = visit, EndsOn = Sunday, CampaignId = null,
        OneOffId = null, IsMissed = isMissed, Reason = reason
    };

    /// <param name="daysBefore">How long before the digest its last day was.</param>
    private async Task<int> AddVisitAsync(int shop, int daysBefore)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        DateOnly endsOn = Sunday.AddDays(-daysBefore);
        var due = new VisitDue
        {
            LocationId = shop, StartsOn = endsOn.AddDays(-6), EndsOn = endsOn, State = VisitDueState.Open
        };
        db.VisitDues.Add(due);
        await db.SaveChangesAsync();
        return due.Id;
    }
}

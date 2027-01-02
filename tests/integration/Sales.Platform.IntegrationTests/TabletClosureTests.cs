extern alias Tablet;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api.Data;
using Sales.Api.Features.Visits;
using Tablet::Sales.Tablet.Core.Visits;
using static Sales.Platform.IntegrationTests.StaffForms;
using RepSnapshot = Tablet::Sales.Tablet.Core.Day.RepSnapshot;
using TabletDays = Tablet::Sales.ClosedDaysDto;

namespace Sales.Platform.IntegrationTests;

/// <summary>Temporary closures that a rep records on a tablet.</summary>
public sealed class TabletClosureTests(StaffSite site) : IClassFixture<StaffSite>
{
    private static readonly DateOnly Today = RepTablet.Today;

    [Fact]
    public async Task Should_CloseTheLocationOnTheWebsite_When_TheRepRecordedItOnTheTablet()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        int visit = await AddVisitAsync(location);
        RepSnapshot day = await site.DownloadAsync(rep);
        Assert.Null(day.FindLocation(location)!.Closure);
        TabletDays days = new(Today, Today.AddDays(6));

        Assert.Empty((await site.SendAcceptedAsync(Closure(day, location, days, null), rep)).Changes);

        using HttpClient browser = site.Browser(rep);
        string hub = await ReadAsync(browser, $"/rep/locations/{location}");
        Assert.Contains($"Closed until {days.EndsOn.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}", hub);
        Assert.Contains("by you", hub);
        Assert.Null(await ScheduledOnAsync(visit));
        RepSnapshot after = await site.DownloadAsync(rep);
        Assert.Equal(days, after.FindLocation(location)!.Closure);

        // The website's own change counts, and the tablet only hears of it.
        TabletDays extended = days with { EndsOn = Today.AddDays(9) };
        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.OK, api.PutAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/closure", new { closure = extended, replaces = days }));
        Assert.Equal(["ClosureChanged"], (await site.SendAcceptedAsync(Closure(after, location, null, days), rep)).Changes);
        after = await site.DownloadAsync(rep);
        Assert.Equal(extended, after.FindLocation(location)!.Closure);

        Assert.Empty((await site.SendAcceptedAsync(Closure(after, location, null, extended), rep)).Changes);
        Assert.Null((await site.DownloadAsync(rep)).FindLocation(location)!.Closure);
    }

    [Fact]
    public async Task Should_RefuseIt_When_ItCannotBeFromTheRepsTablet()
    {
        (StaffSite.Account rep, int location) = await site.AddRepAsync();
        (StaffSite.Account other, int elsewhere) = await site.AddRepAsync();
        RepSnapshot day = await site.DownloadAsync(rep);
        TabletDays days = new(Today, Today.AddDays(6));

        Assert.Equal(400, (await site.SendAsync(Closure(day, location, days, null), other)).RefusedWith);
        Assert.Equal(400, (await site.SendAsync(Closure(day, elsewhere, days, null), rep)).RefusedWith);
        Assert.Equal(400, (await site.SendAsync(
            Closure(day, location, new TabletDays(Today, Today.AddDays(-1)), null), rep)).RefusedWith);
        using HttpClient api = site.Api(rep);
        await AssertStatusAsync(HttpStatusCode.BadRequest, api.PostAsJsonAsync(
            $"/api/v1/staff/rep/locations/{location}/captured-closures", new { closure = days }));
    }

    private static CapturedClosure Closure(RepSnapshot day, int location, TabletDays? days, TabletDays? seen) => new()
    {
        Id = Guid.NewGuid(), RepId = day.RepId, SnapshotId = day.Id, LocationId = location, Location = "Shop",
        Place = "Town", StartedAt = day.TakenAt, SavedAt = DateTimeOffset.UtcNow, Days = days, Seen = seen
    };

    private async Task<int> AddVisitAsync(int location)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        var visit = new VisitDue
        {
            LocationId = location, StartsOn = Today.AddDays(-5), EndsOn = Today.AddDays(14),
            ScheduledOn = Today.AddDays(2), State = VisitDueState.Open
        };
        db.VisitDues.Add(visit);
        await db.SaveChangesAsync();
        return visit.Id;
    }

    private async Task<DateOnly?> ScheduledOnAsync(int visit)
    {
        await using AsyncServiceScope scope = site.ApiServices.CreateAsyncScope();
        OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
        return await db.VisitDues.Where(due => due.Id == visit).Select(due => due.ScheduledOn).SingleAsync();
    }
}

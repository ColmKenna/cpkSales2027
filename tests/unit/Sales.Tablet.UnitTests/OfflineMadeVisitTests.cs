using AngleSharp.Dom;
using Bunit;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.UnitTests;

/// <summary>
///     Visits that a rep makes without a connection. It is Monday 28 December. Murphy's (1) is scheduled for today and due by
///     Saturday 2 January. Harbour Chemist (2) has been overdue since Friday and has no day.
/// </summary>
public sealed class OfflineMadeVisitTests : TabletTestBase
{
    private static readonly VisitStopDto Murphys = new(1);
    private static readonly DateOnly Today = new(2026, 12, 28);

    private static readonly CampaignDto Launch = new(7, "Spring launch", null, null);
    private static readonly OneOffDto Display = new(9, "Fit the display", null);

    [Fact]
    public async Task Should_SayThatTheVisitIsDone_When_TheRepRecordsAnInPersonCall()
    {
        await GoOfflineAsync();
        _tablet.Clock.Advance(TimeSpan.FromMinutes(65));
        await VisitAsync(1);

        Assert.DoesNotContain("Visit due", Text("section.card"));
        Assert.Empty(_screen.FindAll("#planned"));
        await GoAsync("");
        Assert.Contains("Done at 09:05", Text("#today"));
        Assert.DoesNotContain("Visit due", Text("#today"));
        await GoAsync("planner");
        Assert.Contains("Visited", Text("#days .today"));
        Assert.Empty(_screen.FindAll("#days .today form"));
        Assert.Contains("45m of 7h 30m", Text("#days .today"));

        await RestartAsync("#today");
        Assert.Contains("Done at 09:05", Text("#today"));

        // From now on the server's word counts, and this one doesn't know of the visit.
        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        Assert.DoesNotContain("Done", Text("#today"));
    }

    [Fact]
    public async Task Should_LeaveTheOverdueList_When_TheVisitHadNoDay()
    {
        await GoOfflineAsync();
        Assert.Contains("Harbour Chemist", Text("#upcoming"));

        await VisitAsync(2);

        await GoAsync("");
        Assert.DoesNotContain("Harbour Chemist", Text("#upcoming"));
        Assert.DoesNotContain("Harbour Chemist", Text("#today"));
        await GoAsync("planner");
        Assert.DoesNotContain("Harbour Chemist", Text("#no-day"));
    }

    [Fact]
    public async Task Should_StillWaitForTheVisit_When_TheCallIsByPhoneOrIsBeingChanged()
    {
        await GoOfflineAsync();
        await VisitAsync(1, CapturedCall.Phone);
        Assert.True(Stop(Murphys).CanMove(Today));

        await VisitAsync(1);
        Assert.False(Stop(Murphys).CanMove(Today));

        // It may turn out to have been a phone Call.
        await ClickAsync("Edit Call");
        Assert.True(Stop(Murphys).CanMove(Today));
        await _screen.Find("#channel-phone").ChangeAsync(CapturedCall.Phone);
        await ClickAsync("Save Call");
        Assert.True(Stop(Murphys).CanMove(Today));
    }

    [Fact]
    public async Task Should_WaitForAnotherCall_When_TheCampaignOrTheOneOffIsStillOpen()
    {
        _tablet.Day = rep => WithMore(Days.Of(rep, _tablet.Clock.GetUtcNow()));
        await GoOfflineAsync();

        await VisitAsync(1, visitFor: CapturedCall.UsualVisit);

        // The usual visit is made, and the campaign's is the one that waits now.
        await GoAsync("");
        Assert.DoesNotContain("Done", Text("#today"));
        Assert.Contains("Visit due: By Wed 30 Dec 2026", Text("#today"));
        Assert.Contains("Spring launch", Text("#today"));
        Assert.Contains("Murphy's Pharmacy", Text("#upcoming"));

        // The next Call makes the other two, so that one after it has nothing to ask.
        await VisitAsync(1, visitFor: $"{Display.Id}", outcome: 71);
        await GoAsync("");
        Assert.Contains("Done at", Text("#today"));
        Assert.DoesNotContain("Murphy's Pharmacy", Text("#upcoming"));
        await StartAsync(1);
        Assert.DoesNotContain("Fit the display", _screen.Markup);
        Assert.DoesNotContain("Spring launch", _screen.Markup);
    }

    [Fact]
    public async Task Should_NotCompleteAVisit_When_ItBeginsLater()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).Plan(Murphys, stop => stop with
        {
            Visits =
            [
                stop.Visits[0],
                stop.Visits[0] with { Id = 63, StartsOn = Today.AddDays(6), EndsOn = Today.AddDays(30), ScheduledOn = Today.AddDays(7) }
            ]
        });
        await GoOfflineAsync();

        await VisitAsync(1);

        Assert.Equal(["Done", "Open"], Stop(Murphys).Visits.Select(visit => visit.State));
    }

    [Fact]
    public async Task Should_SayThatItWasDoneThatDay_When_TheNextDayHasCome()
    {
        await GoOfflineAsync();
        await VisitAsync(1);
        await GoAsync("planner");
        _tablet.Clock.Advance(TimeSpan.FromHours(17));

        await GoAsync("");

        Assert.Equal("Scheduled for that day", Text("#today h2"));
        Assert.Contains("Done at 08:00", Text("#today"));
        Assert.Empty(_screen.FindAll("#added"));
    }

    /// <summary>Adds a visit of a campaign and a single one-off at Murphy's. The campaign's is on the same day.</summary>
    private static RepSnapshot WithMore(RepSnapshot day)
    {
        var campaignDue = new VisitDueDto(Today.AddDays(-3), Today.AddDays(2), "Open", false, Campaign: Launch);
        var oneOffDue = new VisitDueDto(Today.AddDays(-3), Today.AddDays(3), "Open", false, OneOff: Display);
        return day.Plan(Murphys, stop => stop with
            {
                Visits =
                [
                    stop.Visits[0],
                    Days.Visit(64, campaignDue, Today) with { ScheduledOn = Today, NeedsDay = false, Campaign = Launch }
                ]
            })
            .With(1, location => location with
            {
                OneOffs = [new CallOneOffDto(Display, oneOffDue.EndsOn, false, null, true)],
                Campaigns =
                [
                    new CallCampaignDto(Launch, campaignDue.EndsOn, false, null, true, [new CampaignOutcomeDto("Agreed", true, 71)])
                ]
            }) with
        {
            Today = day.Today with { Visits = [day.Today.Visits[0] with { Campaigns = [Launch] }] },
            Upcoming = [.. day.Upcoming, new UpcomingVisitDto(1, "Murphy's Pharmacy", "Murphy Group", "Rathdrum", oneOffDue, null)]
        };
    }

    private PlannedLocationDto Stop(VisitStopDto stop) => Day.Planner!.Locations.Single(row => row.Stop == stop);

    private async Task GoOfflineAsync()
    {
        await ClickAsync("Sign in");
        _tablet.IsOnline = false;
    }

    private async Task StartAsync(int location)
    {
        await GoAsync($"locations/{location}");
        await _screen.FindAll("button").First(button => button.TextContent is "Record a Call" or "Record another Call")
            .ClickAsync();
    }

    /// <summary>Records and saves a Call, and goes back to its Location when it was a visit.</summary>
    private async Task VisitAsync(
        int location, string channel = CapturedCall.InPerson, string? visitFor = null, int? outcome = null)
    {
        await StartAsync(location);
        await _screen.Find(channel == CapturedCall.Phone ? "#channel-phone" : "#channel-in-person").ChangeAsync(channel);
        if (visitFor is not null)
            await _screen.Find($"[name='VisitFor'][value='{visitFor}']").ChangeAsync(visitFor);
        if (outcome is not null)
            await _screen.Find($"[name='outcome-{Launch.Id}'][value='{outcome}']").ChangeAsync($"{outcome}");
        await _screen.Find("#pitch-notes").InputAsync("Notes");
        await ClickAsync("Save Call");
        if (channel == CapturedCall.InPerson)
            await ClickAsync("Save Call");
    }
}

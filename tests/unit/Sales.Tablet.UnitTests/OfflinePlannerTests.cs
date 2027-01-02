using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.UnitTests;

/// <summary>VP-003 and VP-008: what the Planner says about the two weeks besides the visits that can move.</summary>
public sealed class OfflinePlannerTests : TabletTestBase
{
    [Fact]
    public async Task Should_ListTheVisitsThatOthersCover_When_TheRepIsOff()
    {
        await OpenAsync((planner, today) => planner with
        {
            HandedOver =
            [
                new HandedOverVisitDto(1, "Murphy's Pharmacy", "Rathdrum", "Aoife", today, today),
                new HandedOverVisitDto(77, "Quay Stores", "Arklow", "Brian", null, today.AddDays(4))
            ]
        });

        string covered = _screen.Find("#handed-over").TextContent;
        Assert.Contains("Another rep makes these visits because you are off.", covered);
        Assert.Contains("Aoife covers until Mon 28 Dec 2026 · Scheduled for Monday 28 December", covered);
        Assert.Contains("Brian covers until Fri 1 Jan 2027 · No day yet", covered);

        // One that the tablet doesn't have can't be opened.
        Assert.Equal("locations/1", Assert.Single(_screen.FindAll("#handed-over a")).GetAttribute("href"));

        // Aoife's cover has ended the next day, so what is left there is the rep's again.
        _tablet.Clock.Advance(TimeSpan.FromHours(20));
        await GoAsync("planner");
        Assert.DoesNotContain("Aoife", _screen.Find("#handed-over").TextContent);
        Assert.Contains("Brian", _screen.Find("#handed-over").TextContent);
    }

    [Fact]
    public async Task Should_LeaveTheListOut_When_NobodyCovers()
    {
        await OpenAsync((planner, _) => planner);

        Assert.Empty(_screen.FindAll("#handed-over"));
        Assert.Equal("cycle-end", _screen.Find("main .actions a").GetAttribute("href"));
    }

    [Theory]
    [InlineData(1, "1 visit has no duration, so only its travel counts.")]
    [InlineData(2, "2 visits have no duration, so only their travel counts.")]
    public async Task Should_SayWhatTheDaysTotalLeavesOut_When_AVisitHasNoDuration(int count, string expected)
    {
        await OpenAsync((planner, today) => planner with
        {
            Locations =
            [
                .. planner.Locations.Select((stop, i) => stop with
                {
                    Minutes = i < count ? null : 30, Visits = [stop.Visits[0] with { ScheduledOn = today, NeedsDay = false }]
                })
            ]
        });

        string days = _screen.Find("#days").TextContent;
        Assert.Contains("Each day's total has 15m of travel for every visit.", days);
        Assert.Contains(expected, days);
    }

    [Fact]
    public async Task Should_ShowWhatWasVisited_When_DaysOfTheWeekHavePassed()
    {
        // The week began on Monday 21 December, a week before the tablet's clock.
        await OpenAsync((planner, today) => new PlannerDto(
            today,
            today.AddDays(-7),
            planner.WorkingDay,
            [
                .. planner.Locations.Select((stop, i) => stop with
                {
                    Visits = [stop.Visits[0] with { ScheduledOn = today.AddDays(-6), NeedsDay = i == 1, State = i == 1 ? "Open" : "Done" }]
                })
            ])
        {
            Absences = [new AbsentDaysDto(today.AddDays(-5), today.AddDays(-5), null)]
        });

        string[] passed = [.. _screen.FindAll(".passed-days .week > li").Select(day => day.TextContent)];
        Assert.Equal(7, passed.Length);
        Assert.Contains("No visits", passed[0]);
        Assert.Contains("Tuesday 22 December", passed[1]);
        Assert.Contains("Visited", passed[1]);
        Assert.Contains("Not visited", passed[1]);
        Assert.Contains("Day off", passed[2]);
        Assert.DoesNotContain("No visits", passed[2]);
        Assert.Empty(_screen.FindAll(".passed-days button"));
        Assert.Equal(7, _screen.FindAll("#days > .week > li").Count);
    }

    [Fact]
    public async Task Should_LeavePassedDaysOut_When_TheWeekBeginsToday()
    {
        await OpenAsync((planner, _) => planner);

        Assert.Empty(_screen.FindAll(".passed-days"));
    }

    [Fact]
    public async Task Should_ShowTheVisitsOfAWeekOnAMap_When_ThereIsNoConnection()
    {
        await OpenAsync((planner, today) => planner with
        {
            Locations =
            [
                .. planner.Locations.Select(stop => stop with { TownPosition = new PositionDto(52.8, -6.1) }),
                Days.Stop(3, "Old Mill Stores", "Murphy Group", planner.Locations[0].Location.Town, 30,
                    new PlannedVisitDto(today, today.AddDays(13), "Open", false, today.AddDays(8), false) { Id = 70 })
            ]
        }, day => day.With(1, row => row with { Position = At(52.9, -6.2) }).With(3, row => row with { Position = At(52.7, -6.1) }));
        _tablet.IsOnline = false;

        // Harbour Chemist has no position, and Old Mill Stores has its visit next week.
        Assert.Contains("This week: Mon 28 Dec 2026 to Sun 3 Jan 2027", Text("#map-week"));
        IElement pin = Assert.Single(_screen.FindAll(".pin"));
        Assert.Equal(("M", "Murphy's Pharmacy, Rathdrum: Monday 28 December"), (pin.TextContent, pin.GetAttribute("aria-label")));
        Assert.Contains("day-monday", pin.ClassList);
        Assert.Equal("Rathdrum", _screen.Find(".map-town").TextContent);
        Assert.Contains("Harbour Chemist", Text("#not-on-map"));
        Assert.Contains("Choose a pin to see its Location.", Text("#pin-details"));

        await pin.ClickAsync();
        Assert.Equal("true", _screen.Find(".pin").GetAttribute("aria-expanded"));
        Assert.Contains("Murphy's Pharmacy, Rathdrum", Text("#pin-details h3"));
        Assert.Contains("Monday 28 December", Text("#pin-details h4"));
        await _screen.Find("#pin-details select").ChangeAsync("2026-12-30");
        await _screen.Find("#pin-details form").SubmitAsync();
        Assert.Equal("W", _screen.Find(".pin").TextContent);
        Assert.Contains("Murphy's Pharmacy is on Wednesday 30 December now.", Text("main"));
        await _screen.Find(".pin").ClickAsync();
        Assert.Equal("false", _screen.Find(".pin").GetAttribute("aria-expanded"));

        Assert.Equal("true", Button("Zoom out").GetAttribute("aria-disabled"));
        await ClickAsync("Zoom out");
        Assert.Equal("width: 100%", _screen.Find(".map").GetAttribute("style"));
        for (int i = 0; i < 6; i++)
            await ClickAsync("Zoom in");
        Assert.Equal("width: 3200%", _screen.Find(".map").GetAttribute("style"));
        Assert.Equal("true", Button("Zoom in").GetAttribute("aria-disabled"));

        await _screen.Find("#map-week").ChangeAsync("2027-01-04");
        Assert.Equal("Tu", Assert.Single(_screen.FindAll(".pin")).TextContent);
        Assert.Equal("width: 100%", _screen.Find(".map").GetAttribute("style"));

        static RepPositionDto At(double latitude, double longitude) => new(5, latitude, longitude, 12, null, DateTimeOffset.UnixEpoch);

        IElement Button(string text) => _screen.FindAll("button").Single(button => button.TextContent == text);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task Should_MoveTheFocusToTheVisits_When_APinIsChosenWithoutTouchingIt(int clicks, bool isMoved)
    {
        await OpenAsync((planner, _) => planner, day => day.With(1, row => row with { Position = new RepPositionDto(5, 52.9, -6.2, 12, null, DateTimeOffset.UnixEpoch) }));
        int before = FocusCalls();
        string details = ReferenceTo("#pin-details");

        await _screen.Find(".pin").ClickAsync(new MouseEventArgs { Detail = clicks });

        Assert.Contains("Murphy's Pharmacy", Text("#pin-details h3"));
        Assert.Equal(isMoved ? before + 1 : before, FocusCalls());
        if (isMoved)
            AssertFocused(details);

        // Choosing it again hides the visits, so the focus stays on the pin.
        await _screen.Find(".pin").ClickAsync(new MouseEventArgs { Detail = clicks });
        Assert.Equal(isMoved ? before + 1 : before, FocusCalls());
    }

    [Fact]
    public async Task Should_PutTheLocationOnTheMap_When_TheRepTookItsPositionWithoutAConnection()
    {
        await OpenAsync((planner, _) => planner);
        _tablet.IsOnline = false;
        Assert.Empty(_screen.FindAll(".map"));
        Assert.Contains("Harbour Chemist", Text("#not-on-map"));
        Assert.True(await Day.Positions.TakeAsync(Day.Snapshot!, Day.Snapshot!.FindLocation(2)!, new ReadPositionDto(52.79, -6.15, 12)));

        await GoAsync("planner");

        IElement pin = Assert.Single(_screen.FindAll(".pin"));
        Assert.Equal(("", "Harbour Chemist, Arklow: no day yet"), (pin.TextContent, pin.GetAttribute("aria-label")));
        Assert.Contains("day-none", pin.ClassList);
        Assert.Equal("500 m", _screen.Find(".map-scale").TextContent);
        await pin.ClickAsync();
        Assert.Contains("Needs a day", Text("#pin-details h4"));
        Assert.DoesNotContain("Harbour Chemist", Text("#not-on-map"));
    }

    /// <summary>Downloads a day with this planner, and opens it.</summary>
    private async Task OpenAsync(Func<PlannerDto, DateOnly, PlannerDto> change, Func<RepSnapshot, RepSnapshot>? alter = null)
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()) is var day
            ? (alter?.Invoke(day) ?? day) with { Planner = change(day.Planner, day.Today.Date) }
            : day;
        await ClickAsync("Sign in");
        await GoAsync("planner");
    }
}

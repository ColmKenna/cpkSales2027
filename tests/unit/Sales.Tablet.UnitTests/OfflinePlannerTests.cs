using Bunit;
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

    /// <summary>Downloads a day with this planner, and opens it.</summary>
    private async Task OpenAsync(Func<PlannerDto, DateOnly, PlannerDto> change)
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()) is var day
            ? day with { Planner = change(day.Planner, day.Today.Date) }
            : day;
        await ClickAsync("Sign in");
        await GoAsync("planner");
    }
}

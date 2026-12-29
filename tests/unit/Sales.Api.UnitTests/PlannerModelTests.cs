using System.Globalization;
using System.Text.RegularExpressions;
using Sales.Web.Services;

namespace Sales.Api.UnitTests;

public sealed class PlannerModelTests
{
    // Wednesday.
    private static readonly DateOnly Today = new(2026, 10, 14);
    private static readonly PositionDto Rathdrum = new(52.9329, -6.2244);

    [Fact]
    public void Should_PutTheMostUrgentTownFirst_When_LocationsWaitForADay()
    {
        var planner = new PlannerDto(Today, Today.AddDays(-2), new WorkingDayDto(480, 15),
        [
            At(1, "Arklow", Visit(5, 11)),
            At(2, "Rathdrum", Visit(1, 8)),
            At(3, "Arklow", Visit(-40, -3)),
            At(4, "Gorey", Visit(1, 2, scheduledOn: 1))
        ]);

        Assert.Equal(
            ["Arklow: 3, 1", "Rathdrum: 2"],
            planner.UnscheduledTowns.Select(town =>
                $"{town.Town.Name}: {string.Join(", ", town.Locations.Select(location => location.Location.Id))}"));
        Assert.Equal([4], planner.On(Today.AddDays(1)).Select(location => location.Location.Id));
        Assert.Equal("Mon 12 Oct 2026 to Sun 18 Oct 2026", planner.WeekText);
        Assert.True(planner.IsThisWeek);
        Assert.False((planner with { Today = Today.AddDays(5) }).IsThisWeek);
        Assert.Equal(["M", "Tu", "W", "Th", "F", "Sa", "Su"], planner.Days.Select(PlannerDto.Mark));
    }

    [Fact]
    public void Should_DescribeEachDeadlineOnce_When_SeveralVisitsAreWaiting()
    {
        PlannedLocationDto location = At(1, "Arklow",
            Visit(-20, -10), Visit(-9, -3), Visit(-2, 4), Visit(2, 11), Visit(0, 20, scheduledOn: 0));

        Assert.Equal(
            [
                "Overdue since Sun 4 Oct 2026 (2 visits)",
                "By Sun 18 Oct 2026",
                "From Fri 16 Oct 2026 to Sun 25 Oct 2026"
            ],
            location.DescribeDeadlines(Today));
        Assert.Equal(["Overdue since Sun 11 Oct 2026"], At(1, "Arklow", Visit(-9, -3)).DescribeDeadlines(Today));
    }

    [Fact]
    public void Should_SayWhatBecameOfAVisit_When_ItsDayHasCome()
    {
        PlannedLocationDto location =
            At(1, "Arklow", Visit(-9, 9, scheduledOn: -1), Visit(-9, 9, scheduledOn: 0), Visit(-9, 9, 1, "Done"));

        Assert.Equal("Not visited", location.DescribeResult(Today.AddDays(-1), Today));
        Assert.Null(location.DescribeResult(Today, Today));
        Assert.Equal("Visited", location.DescribeResult(Today.AddDays(1), Today));
        Assert.Equal([Today, Today.AddDays(1)], location.Days);
        Assert.Equal(Today.AddDays(-1), location.MissedDay);
        Assert.Equal([false, true, false], new[] { -1, 0, 1 }.Select(day => location.CanMove(Today.AddDays(day))));

        // The missed visit comes first when the rep picks the Location.
        Assert.Null(location.DayToMove);
        Assert.Equal(Today, At(1, "Arklow", Visit(-9, 9, scheduledOn: 0)).DayToMove);
        Assert.False(At(1, "Arklow", Visit(-9, 9, 0, "Done")).CanSchedule);
    }

    [Fact]
    public void Should_SayWhyADayIsNotOffered_When_TheVisitCannotBeMadeOnIt()
    {
        PlannedLocationDto location = At(1, "Arklow", Visit(2, 20), Visit(-5, 8, scheduledOn: 1)) with
        {
            Closure = new ClosedDaysDto(Today.AddDays(3), Today.AddDays(4))
        };

        Assert.Equal("The visit is not due yet on this day.", location.FindProblem(Today, Today, null, isOff: false));
        Assert.Null(location.FindProblem(Today, Today, Today.AddDays(1), isOff: false));
        Assert.Null(location.FindProblem(Today.AddDays(2), Today, null, isOff: false));
        Assert.Equal("The Location is temporarily closed on this day.", location.FindProblem(Today.AddDays(4), Today, null, isOff: false));
        Assert.Equal("You are off on this day.", location.FindProblem(Today.AddDays(2), Today, null, isOff: true));
    }

    [Fact]
    public void Should_PutTheVisitAtTheEndOfItsTown_When_ItGotTheDayLast()
    {
        var planner = new PlannerDto(Today, Today.AddDays(-2), new WorkingDayDto(480, 15),
        [
            At(1, "Rathdrum", SetAt(3)), At(2, "Arklow", SetAt(9)), At(3, "Rathdrum", SetAt(1), SetAt(8)),
            At(4, "Arklow", SetAt(2)), At(5, "Rathdrum", Visit(-5, 8, scheduledOn: 1))
        ]);

        Assert.Equal([4, 2, 5, 3, 1], planner.On(Today.AddDays(1)).Select(location => location.Location.Id));

        static PlannedVisitDto SetAt(int hour) => Visit(-5, 8, scheduledOn: 1) with
        {
            ScheduledAtUtc = new DateTimeOffset(2026, 10, 13, hour, 0, 0, TimeSpan.Zero)
        };
    }

    [Fact]
    public void Should_ListTheDayInTheRepsSequence_When_TheyChoseOne()
    {
        var planner = new PlannerDto(Today, Today.AddDays(-2), new WorkingDayDto(480, 15),
        [
            At(1, "Rathdrum", Placed(1)), At(2, "Arklow", Placed(2)), At(3, "Rathdrum", Placed(3)),
            At(4, "Bray", Placed(4)), At(5, "Arklow", Placed(null)), At(6, "Rathdrum", Placed(null)),
            At(7, "Carnew", Placed(null)), At(8, "Arklow", Placed(9) with { ScheduledOn = Today.AddDays(2) })
        ]);

        Assert.Equal([1, 2, 5, 3, 6, 4, 7], planner.On(Today.AddDays(1)).Select(location => location.Location.Id));

        static PlannedVisitDto Placed(int? number) => Visit(-5, 8, scheduledOn: 1) with { SequenceNumber = number };
    }

    [Fact]
    public void Should_OfferTheRestOfTheTown_When_OneOfItsVisitsMoved()
    {
        DateOnly from = Today.AddDays(1), to = Today.AddDays(6);
        var planner = new PlannerDto(Today, Today.AddDays(-2), new WorkingDayDto(480, 15),
        [
            At(1, "Rathdrum", Visit(-5, 8, scheduledOn: 1)),
            At(2, "Rathdrum", Visit(-5, 4, scheduledOn: 1), Visit(5, 11)),
            At(3, "Rathdrum", Visit(-5, 8, scheduledOn: 1)) with { Closure = new ClosedDaysDto(to, to) },
            At(4, "Rathdrum", Visit(-5, 8, 1, "Done")),
            At(5, "Rathdrum", Visit(-5, 8, scheduledOn: 2)),
            At(6, "Arklow", Visit(-5, 8, scheduledOn: 1))
        ]);
        int rathdrum = planner.Locations[0].Location.Town.Id;

        TownMove move = planner.OfferTownMove(rathdrum, from, to)!;
        Assert.Equal(
            [
                (1, null, null), (2, Today.AddDays(4), null),
                (3, (DateOnly?)null, "The Location is temporarily closed on this day.")
            ],
            move.Visits.Select(visit => (visit.Location.Location.Id, visit.MissedDeadline, visit.Problem)));

        // The new day can be in the next week, where the rep can be off too.
        Assert.Equal((Today, Today.AddDays(11)), (planner.DaysToMoveTo.First(), planner.DaysToMoveTo.Last()));
        Assert.Null((planner with { Absences = [new AbsentDaysDto(to, to, null)] }).OfferTownMove(rathdrum, from, to));
        Assert.Null(planner.OfferTownMove(rathdrum, Today, to));
    }

    [Fact]
    public void Should_SayNotVisitedAndStayPut_When_AVisitWasMissed()
    {
        PlannedLocationDto location = At(1, "Arklow", Visit(-20, -10, -1, "Missed"));

        Assert.Equal("Not visited", location.DescribeResult(Today.AddDays(-1), Today));
        Assert.False(location.CanSchedule);
        Assert.False(location.CanMove(Today.AddDays(-1)));
    }

    [Fact]
    public void Should_AddTheVisitsAndTheirTravel_When_ADayIsPlanned()
    {
        var planner = new PlannerDto(Today, Today.AddDays(-2), new WorkingDayDto(480, 20),
        [
            // One visit completes both, and takes as long as the longest that was asked for.
            At(1, "Arklow", Visit(-20, -10, 1, minutes: 200), Visit(-9, 9, 1), Visit(-9, 9, 2, minutes: 10)) with { Minutes = 30 },
            At(2, "Arklow", Visit(-9, 9, 1, "Done")) with { Minutes = 240 },
            At(3, "Arklow", Visit(-9, 9, 3)),
            At(4, "Arklow", Visit(-9, 9, scheduledOn: -1)) with { Minutes = 45 },
            At(5, "Arklow", Visit(-9, 9)) with { Minutes = 45 }
        ]);

        Assert.Equal(new DayLoad(480, 480, 0), planner.LoadOn(Today.AddDays(1)));
        Assert.Equal(new DayLoad(30, 480, 0), planner.LoadOn(Today.AddDays(2)));
        Assert.Equal(new DayLoad(20, 480, 1), planner.LoadOn(Today.AddDays(3)));
        Assert.Null(planner.LoadOn(Today));
        Assert.Null(planner.LoadOn(Today.AddDays(-1)));
        Assert.Equal((45, null), (planner.Locations[4].UnscheduledMinutes, planner.Locations[2].UnscheduledMinutes));
    }

    [Fact]
    public void Should_ShortenTheWorkingDay_When_TheRepIsOffForPartOfIt()
    {
        var planner = new PlannerDto(Today, Today.AddDays(-2), new WorkingDayDto(480, 20),
            [At(1, "Arklow", Visit(-9, 9, 0), Visit(-9, 9, 1), Visit(-9, 9, 2)) with { Minutes = 250 }])
        {
            Absences =
            [
                new AbsentDaysDto(Today.AddDays(-3), Today, null),
                new AbsentDaysDto(Today.AddDays(1), Today.AddDays(1), 240)
            ]
        };

        Assert.True(planner.IsOff(Today));
        Assert.Null(planner.LoadOn(Today));
        Assert.False(planner.IsOff(Today.AddDays(1)));
        Assert.Equal(240, planner.MinutesOff(Today.AddDays(1)));
        Assert.Equal("4h 30m of 4h · Over by 30m", planner.LoadOn(Today.AddDays(1))!.Text);
        Assert.Equal("4h 30m of 8h", planner.LoadOn(Today.AddDays(2))!.Text);
    }

    [Theory]
    [InlineData(500, "8h 20m of 8h · Over by 20m")]
    [InlineData(480, "8h of 8h")]
    [InlineData(45, "45m of 8h")]
    [InlineData(600, "10h of 8h · Over by 2h")]
    public void Should_SayHowFarTheDayIsOver_When_ItsVisitsDoNotFit(int minutes, string text) =>
        Assert.Equal(text, new DayLoad(minutes, 480, 0).Text);

    [Fact]
    public void Should_KeepShapeAndDistance_When_PositionsArePlaced()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            // 0.1 degrees each way is 11.12 km to the north, but only 6.7 km to the east here.
            var northEast = new PositionDto(Rathdrum.Latitude + 0.1, Rathdrum.Longitude + 0.1);
            var map = new PlannerMap([Rathdrum, northEast]);
            (double left, double top) = Read(map.Place(Rathdrum));
            (double right, double up) = Read(map.Place(northEast));
            Assert.Equal((90, 10), (Math.Round(top), Math.Round(up)));
            Assert.Equal(100, left + right, 1);

            // The map is 4 wide to 3 high, so the same share of it is longer from left to right.
            Assert.Equal(6.7 / 11.12, (right - left) * 4 / 3 / (top - up), 2);
            Assert.Equal("2 km", map.ScaleText);
            Assert.Equal(11.12 / 2, (top - up) * 3 / 4 / Read($"left: 0%; top: {map.ScaleStyle[7..]}").Top, 1);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Should_PutItInTheMiddle_When_ThereIsOnePosition()
    {
        var map = new PlannerMap([Rathdrum]);

        Assert.Equal("left: 50.00%; top: 50.00%", map.Place(Rathdrum));
        Assert.Equal("500 m", map.ScaleText);
    }

    [Fact]
    public void Should_KeepAOneOffVisitApart_When_TheLocationHasAUsualVisitToo()
    {
        var oneOff = new OneOffDto(7, "Range order closes", null, null, 45);
        PlannedLocationDto usual = At(1, "Arklow", Visit(-5, 8, scheduledOn: 1));
        PlannedLocationDto asked = usual with { OneOff = oneOff };
        var planner = new PlannerDto(Today, Today.AddDays(-2), new WorkingDayDto(480, 15), [usual, asked]);

        Assert.Equal(["1", "1-7"], planner.On(Today.AddDays(1)).Select(location => location.Stop.ToString()));
        Assert.Equal(["Shop 1", "Shop 1 (one-off visit)"], planner.Locations.Select(location => location.Name));
    }

    [Theory]
    [InlineData("12", 12, null)]
    [InlineData("12-345", 12, 345)]
    [InlineData("", null, null)]
    [InlineData("12-", null, null)]
    [InlineData("-345", null, null)]
    [InlineData("12-3-4", null, null)]
    [InlineData("Murphy's", null, null)]
    public void Should_ReadAStop_When_AFormSendsIt(string text, int? locationId, int? oneOffId)
    {
        Assert.Equal(locationId is not null, VisitStopDto.TryParse(text, null, out VisitStopDto stop));
        if (locationId is { } id)
        {
            Assert.Equal(new VisitStopDto(id, oneOffId), stop);
            Assert.Equal(text, stop.ToString());
        }
    }

    private static (double Left, double Top) Read(string style)
    {
        MatchCollection numbers = Regex.Matches(style, @"([\d.]+)%");
        return (double.Parse(numbers[0].Groups[1].Value, CultureInfo.InvariantCulture),
            double.Parse(numbers[1].Groups[1].Value, CultureInfo.InvariantCulture));
    }

    private static PlannedLocationDto At(int id, string town, params PlannedVisitDto[] visits) =>
        new(new LocationDto(id, $"Shop {id}", new TownDto(town[0], town, "Wicklow", "Leinster")),
            "Murphy Group", null, null, null, null, visits);

    private static PlannedVisitDto Visit(int starts, int ends, int? scheduledOn = null, string state = "Open", int? minutes = null) =>
        new(Today.AddDays(starts), Today.AddDays(ends), state, state == "Open" && ends < 0,
            scheduledOn is { } day ? Today.AddDays(day) : null, state == "Open" && scheduledOn is null or < 0, minutes);
}

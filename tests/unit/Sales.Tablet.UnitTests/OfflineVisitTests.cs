using System.Net;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Visits;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.UnitTests;

/// <summary>
///     Visits that a rep moves without a connection. It is Monday 28 December: Murphy's (1) is scheduled for today and due by
///     Saturday 2 January, and Harbour Chemist (2) has been overdue since Friday and needs a day.
/// </summary>
public sealed class OfflineVisitTests : TabletTestBase
{
    private static readonly VisitStopDto Murphys = new(1), Harbour = new(2);
    private static readonly DateOnly Today = new(2026, 12, 28);
    private MoveBook Moves => _app.Services.GetRequiredService<MoveBook>();

    [Fact]
    public async Task Should_SendTheMoveAtTheNextSync_When_TheRepMovedAVisitOffline()
    {
        await GoOfflineAsync();
        await GoAsync("planner");
        await MoveAsync(Murphys, "2026-12-30");
        Assert.Contains("Murphy's Pharmacy is on Wednesday 30 December now.", _screen.Find(".alert-success[role=status]").TextContent);
        Assert.Contains("goes at your next Sync", _screen.Find(".alert-success[role=status]").TextContent);
        Assert.Equal([new DateOnly(2026, 12, 30)], DaysOf(Murphys));

        await GoAsync("");
        Assert.Contains("Moved to Wednesday 30 December", _screen.Find("#today").TextContent);
        Assert.Contains("1 Visit move is not sent yet", _screen.Find("#unsent").TextContent);

        // It is still there after the app was closed.
        await RestartAsync("#today");
        Assert.Equal([new DateOnly(2026, 12, 30)], DaysOf(Murphys));
        CapturedMove move = Assert.Single(Moves.Unsent);

        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        (string path, JsonElement sent) = Assert.Single(_tablet.OthersSent);
        Assert.Equal("/api/v1/staff/rep/locations/1/visit-moves", path);
        Assert.Equal(
            (move.Id, "2026-12-28", "2026-12-30"),
            (sent.GetProperty("submissionId").GetGuid(), sent.GetProperty("from").GetString(), sent.GetProperty("day").GetString()));
        Assert.Equal(move.SnapshotId, sent.GetProperty("captured").GetProperty("snapshotId").GetGuid());
        JsonElement visit = Assert.Single(sent.GetProperty("visits").EnumerateArray());
        Assert.Equal((61, "2027-01-02"), (visit.GetProperty("id").GetInt32(), visit.GetProperty("endsOn").GetString()));
        Assert.Contains("1 Visit move sent.", Day.Message!.Text);

        // From now on the server's word counts, which this one leaves as it was.
        Assert.Equal([Today], DaysOf(Murphys));
        Assert.Empty(Day.Unsent);
    }

    [Fact]
    public async Task Should_KeepShowingTheMove_When_ItWasSentButTheDayCouldNotBeDownloaded()
    {
        await GoOfflineAsync();
        await GoAsync("planner");
        await MoveAsync(Murphys, "2026-12-30");
        (_tablet.IsOnline, _tablet.ApiStatus) = (true, HttpStatusCode.InternalServerError);

        await ClickAsync("Sync");

        Assert.Equal(WorkState.Sent, Assert.Single(Moves.All).State);
        Assert.Equal([new DateOnly(2026, 12, 30)], DaysOf(Murphys));
    }

    [Fact]
    public async Task Should_SendOnlyTheLastDay_When_TheRepMovesAVisitTwice()
    {
        await GoOfflineAsync();
        await GoAsync("planner");
        await MoveAsync(Murphys, "2026-12-30");
        await MoveAsync(Murphys, "2026-12-31");

        CapturedMove move = Assert.Single(Moves.All);
        Assert.Equal((Today, new DateOnly(2026, 12, 31)), (move.From!.Value, move.Day!.Value));
        Assert.Single(_tablet.Files("moves"));

        // Back where it was, there is nothing to send.
        await MoveAsync(Murphys, "2026-12-28");
        Assert.Empty(Moves.All);
        Assert.Empty(_tablet.Files("moves"));
        Assert.Equal([Today], DaysOf(Murphys));
    }

    [Fact]
    public async Task Should_MoveOnlyTheRest_When_AnEarlierMoveMayHaveArrived()
    {
        await GoOfflineAsync();
        await GoAsync("planner");
        await MoveAsync(Murphys, "2026-12-30");
        Moves.All.Single().MayHaveArrived = true;
        _tablet.Clock.Advance(TimeSpan.FromMinutes(1));

        await MoveAsync(Murphys, "2026-12-28");

        Assert.Equal([Today, new DateOnly(2026, 12, 30)], Moves.All.Select(move => move.Day!.Value));
        Assert.Equal([Today], DaysOf(Murphys));
        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        Assert.Equal(["2026-12-30", "2026-12-28"], _tablet.OthersSent.Select(sent => sent.Work.GetProperty("day").GetString()));
    }

    [Fact]
    public async Task Should_AskFirst_When_TheDayIsAfterTheDeadline()
    {
        await GoOfflineAsync();
        await GoAsync("planner");
        await MoveAsync(Murphys, "2027-01-04");
        Assert.Contains("Murphy's Pharmacy is due by Sat 2 Jan 2027.", _screen.Find("[role=alert]").TextContent);
        Assert.Empty(Moves.All);

        await ClickAsync("Choose another day");
        Assert.Empty(_screen.FindAll("[role=alert]"));
        await MoveAsync(Murphys, "2027-01-04");
        await ClickAsync("Schedule it anyway");

        Assert.Equal(new DateOnly(2027, 1, 4), Assert.Single(Moves.All).Day);
    }

    [Fact]
    public async Task Should_GiveAVisitADay_When_ItHasNone()
    {
        await GoOfflineAsync();
        await GoAsync("planner");
        Assert.Contains("Overdue since Fri 25 Dec 2026", _screen.Find("#no-day").TextContent);
        await MoveAsync(Harbour, "2026-12-28");
        Assert.Contains("was due by", _screen.Find("[role=alert]").TextContent);
        await ClickAsync("Schedule it anyway");

        Assert.Equal([Today], DaysOf(Harbour));
        Assert.Contains("has a day", _screen.Find("#no-day").TextContent);
        Assert.Equal((null, Today), (Moves.All.Single().From, Moves.All.Single().Day!.Value));
        await GoAsync("");
        Assert.Contains("Harbour Chemist", _screen.Find("#today").TextContent);
        Assert.Contains("Scheduled for Monday 28 December", _screen.Find("#upcoming").TextContent);
    }

    [Fact]
    public async Task Should_TakeAVisitOffItsDay_When_TheRepDoesSoAtTheLocation()
    {
        await GoOfflineAsync();
        await GoAsync("locations/1");

        await ClickAsync("Take off this day");

        Assert.Contains("Murphy's Pharmacy has no day now.", _screen.Find("#planned").TextContent);
        Assert.Empty(DaysOf(Murphys));
        CapturedMove move = Assert.Single(Moves.All);
        Assert.Equal((Today, null), (move.From!.Value, move.Day));
        await GoAsync("");
        Assert.Contains("Taken off its day", _screen.Find("#today").TextContent);
        await GoAsync(move.Page);
        Assert.Contains("Ready to send.", _screen.Markup);
        await ClickAsync("Delete");
        await ClickAsync("Delete the Visit move");
        Assert.Equal([Today], DaysOf(Murphys));
    }

    [Fact]
    public async Task Should_NotOfferADay_When_TheVisitCantBeMadeOnIt()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow())
            .Plan(planner => planner.Locations, [new AbsentDaysDto(new(2026, 12, 29), new(2026, 12, 29), null)])
            .Plan(Murphys, stop => stop with
            {
                Closure = new ClosedDaysDto(new(2026, 12, 30), new(2026, 12, 31)),
                Cover = new RepCoverDto("Aoife", new(2027, 1, 4))
            });
        await GoOfflineAsync();
        await GoAsync("planner");

        string[] closed =
        [
            .. Form(Murphys).QuerySelectorAll("option[disabled]").Select(option => option.TextContent)
        ];
        Assert.Equal(9, closed.Length);
        Assert.Equal("Tuesday 29 December: You are off on this day.", closed[0]);
        Assert.Equal("Wednesday 30 December: The Location is temporarily closed on this day.", closed[1]);
        Assert.Equal("Tuesday 5 January: Your cover for this visit ends before this day.", closed[3]);
        await MoveAsync(Murphys, "2026-12-29");
        Names.AssertStartWithTheirText(_screen);
        IElement problem = _screen.Find("[role=alert]");
        Assert.Contains("You are off on this day.", problem.TextContent);
        IElement choice = Form(Murphys).QuerySelector("select")!;
        Assert.Equal((problem.Id, "true"), (choice.GetAttribute("aria-describedby"), choice.GetAttribute("aria-invalid")));
        Assert.Empty(Moves.All);
    }

    [Fact]
    public async Task Should_ShowTheSuggestedDayAndMoveOnlyTheOneOff_When_AManagerAskedForOne()
    {
        var oneOff = new OneOffDto(77, "Range order closes", null, new(2026, 12, 30));
        _tablet.Day = rep =>
        {
            RepSnapshot day = Days.Of(rep, _tablet.Clock.GetUtcNow());
            return day.Plan(planner =>
            [
                .. planner.Locations,
                planner.Locations[1] with
                {
                    OneOff = oneOff, Visits = [planner.Locations[1].Visits[0] with { Id = 77, ScheduledOn = null }]
                }
            ]);
        };
        await GoOfflineAsync();
        await GoAsync("planner");
        VisitStopDto stop = new(1, 77);
        Assert.Contains("Suggested Day: Wed 30 Dec 2026", Form(stop).TextContent);

        await MoveAsync(stop, "2026-12-29");

        CapturedMove move = Assert.Single(Moves.All);
        Assert.Equal((77, 77, "Murphy's Pharmacy (one-off visit)"), (move.OneOffId!.Value, move.Visits.Single().Id, move.About));
        Assert.Equal([Today], DaysOf(Murphys));
    }

    [Fact]
    public async Task Should_ShowTheOfficesVersion_When_ItOvertookTheMove()
    {
        await GoOfflineAsync();
        await GoAsync("planner");
        await MoveAsync(Murphys, "2026-12-30");
        CapturedMove move = Moves.All.Single();
        (_tablet.IsOnline, _tablet.Conflicts) = (true, ["Covered"]);
        _tablet.Day = rep =>
        {
            RepSnapshot day = Days.Of(rep, _tablet.Clock.GetUtcNow());
            return day.Plan(planner => [planner.Locations[0]], conflicts:
            [
                new ScheduleConflictDto(5, 1, "Murphy's Pharmacy", "Rathdrum", "Wicklow", "Colm", day.TakenAt, Today,
                    new(2026, 12, 30), "Covered", "Aoife", new(2026, 12, 8), new(2027, 1, 2), null, null, null, null)
            ]);
        };

        await ClickAsync("Sync");

        Assert.True(Day.Message!.IsProblem);
        Assert.Contains("The office had changed 1 visit that you moved. See Schedule Conflicts in your Planner.", Day.Message.Text);
        Assert.DoesNotContain("is on Wednesday 30 December now", _screen.Markup);
        string shown = _screen.Find("#conflicts").TextContent;
        Assert.Contains("You moved it from Mon 28 Dec 2026 to Wed 30 Dec 2026. Aoife covers this visit.", shown);
        Assert.DoesNotContain("Resolve", shown);
        await GoAsync("");
        Assert.Contains("See Schedule Conflicts", _screen.Find("#conflicts").TextContent);
        await GoAsync(move.Page);
        Assert.Contains("A manager gave this visit to another rep to cover.", _screen.Markup);
    }

    [Theory]
    [InlineData("VisitSettled", "had been made or missed already")]
    [InlineData("VisitMovedLater", "on the website after this")]
    public async Task Should_SayWhyTheVisitDidNotMove_When_TheServerLeftIt(string change, string expected)
    {
        await GoOfflineAsync();
        await GoAsync("planner");
        await MoveAsync(Murphys, "2026-12-30");
        (_tablet.IsOnline, _tablet.Changes) = (true, [change]);

        await ClickAsync("Sync");

        Assert.Equal([Today], DaysOf(Murphys));
        await GoAsync(Moves.All.Single().Page);
        Assert.Contains(expected, _screen.Find(".notice").TextContent);
        await ClickAsync("Open on website");
        Assert.Equal(["https://website.test/rep/planner?selected=1"], _tablet.Opened);
    }

    [Fact]
    public async Task Should_CountAnotherDayAsToday_When_TheRepOpensTheirDayAfterMidnight()
    {
        _tablet.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 28, 20, 0, 0, TimeSpan.Zero));
        await GoOfflineAsync();
        await GoAsync("planner");
        await MoveAsync(Murphys, "2026-12-29");
        await GoAsync("");
        _tablet.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 29, 7, 0, 0, TimeSpan.Zero));
        await GoAsync("planner");
        await GoAsync("");

        Assert.Contains("As of 28 December sync", _screen.Markup);
        Assert.Contains("Planned for today", _screen.Find("#added").TextContent);
        Assert.Contains("Murphy's Pharmacy", _screen.Find("#added").TextContent);
        Assert.Contains("Moved to Tuesday 29 December", _screen.Find("#today").TextContent);
    }

    /// <summary>
    ///     Three more visits are on today in Murphy's town: one that is overdue since Friday, one that is not on the tablet
    ///     and one at a Location that is closed until Wednesday.
    /// </summary>
    [Fact]
    public async Task Should_MoveTheRestOfTheTown_When_TheRepMovesOneOfItsVisits()
    {
        VisitStopDto mill = new(3), closed = new(4), elsewhere = new(5);
        _tablet.Day = rep =>
        {
            RepSnapshot day = Days.Of(rep, _tablet.Clock.GetUtcNow());
            PlannedLocationDto murphys = day.Planner.Locations.Single(row => row.Stop == Murphys);
            TownDto town = murphys.Location.Town;
            return day.Plan(planner =>
            [
                murphys,
                OnToday(Days.Stop(2, "Harbour Chemist", "Byrne Ltd", town, null), 62) with
                {
                    Visits = [murphys.Visits[0] with { Id = 62, StartsOn = new(2026, 12, 1), EndsOn = new(2026, 12, 25) }]
                },
                OnToday(Days.Stop(3, "Old Mill Stores", "Murphy Group", town, null), 63),
                OnToday(Days.Stop(4, "Keogh's", "Murphy Group", town, null), 64) with
                {
                    Closure = new ClosedDaysDto(new(2026, 12, 28), new(2026, 12, 30))
                },
                OnToday(Days.Stop(5, "Gone Stores", "Murphy Group", town, null), 65)
            ]) with { Locations = [.. day.Locations, day.Locations[0] with { Match = day.Locations[0].Match with { Id = 4, Name = "Keogh's" } }] };

            PlannedLocationDto OnToday(PlannedLocationDto stop, int visit) =>
                stop with { Visits = [murphys.Visits[0] with { Id = visit }] };
        };
        await GoOfflineAsync();
        await GoAsync("planner");

        // Only moving from one day to another offers it.
        await ClickAsync("Take off this day", "Take off this day: Murphy's Pharmacy");
        Assert.Empty(_screen.FindAll("#town-move"));
        await MoveAsync(Murphys, "2026-12-28");
        Assert.Empty(_screen.FindAll("#town-move"));

        await MoveAsync(Murphys, "2026-12-29");
        Assert.Contains("Move your other visits in Rathdrum to Tuesday 29 December too?", _screen.Find("#town-move legend").TextContent);
        Assert.Contains("They are still on Monday 28 December.", _screen.Find("#town-move").TextContent);
        Assert.Equal(
            [("Harbour Chemist", false, false), ("Keogh's", false, true), ("Old Mill Stores", true, false)],
            _screen.FindAll("#town-move label").Select(label =>
            {
                IElement tick = label.QuerySelector("input")!;
                return (label.QuerySelector("span")!.FirstChild!.TextContent.Trim(), tick.HasAttribute("checked"), tick.HasAttribute("disabled"));
            }).Order());
        Assert.Contains("Was due by Fri 25 Dec 2026. The new day is after that.", _screen.Find("#town-move").TextContent);

        // The offer goes when the rep leaves them, and comes again with the next move. The late one goes only once it is ticked.
        await ClickAsync("Leave them");
        Assert.Empty(_screen.FindAll("#town-move"));
        Assert.Contains("Murphy's Pharmacy is on Tuesday 29 December now.", _screen.Find(".alert-success[role=status]").TextContent);
        Assert.Single(Moves.All);
        await MoveAsync(Murphys, "2026-12-28");
        await MoveAsync(Murphys, "2026-12-29");
        await _screen.FindAll("#town-move label").Single(label => label.TextContent.Contains("Harbour")).QuerySelector("input")!.ChangeAsync(true);
        await _screen.Find("#town-move").SubmitAsync();

        Assert.Contains("2 more visits are scheduled for Tuesday 29 December.", _screen.Find(".alert-success[role=status]").TextContent);
        Assert.Empty(_screen.FindAll("#town-move"));
        DateOnly tuesday = new(2026, 12, 29);
        Assert.Equal(
            [[tuesday], [tuesday], [tuesday], [Today], [Today]],
            new[] { Murphys, Harbour, mill, closed, elsewhere }.Select(DaysOf));
        Assert.Equal([61, 62, 63], Moves.Unsent.Select(move => move.Visits.Single().Id).Order());
        Assert.All(Moves.Unsent, move => Assert.Equal((Today, tuesday), (move.From!.Value, move.Day!.Value)));
    }

    [Fact]
    public async Task Should_SayThatTheRestDidNotMove_When_TheTabletIsFull()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()).Plan(planner =>
        [
            planner.Locations[1],
            planner.Locations[1] with
            {
                Location = new LocationDto(3, "Old Mill Stores", planner.Locations[1].Location.Town),
                Visits = [planner.Locations[1].Visits[0] with { Id = 63 }]
            }
        ]);
        await GoOfflineAsync();
        await GoAsync("planner");
        await MoveAsync(Murphys, "2026-12-29");
        _tablet.FillUp("moves");

        await _screen.Find("#town-move").SubmitAsync();

        Assert.Equal(
            "No other visits were moved. 1 could not be saved. The tablet may be full. Free some space and move the ticked visits again.",
            _screen.Find("#town-move [role=alert]").TextContent);
        Assert.Equal([Today], DaysOf(new VisitStopDto(3)));
        Assert.True(_screen.Find("#town-move input").HasAttribute("checked"));
    }

    private DateOnly[] DaysOf(VisitStopDto stop) => [.. Day.Planner!.Locations.Single(row => row.Stop == stop).Days];

    private async Task GoOfflineAsync()
    {
        await ClickAsync("Sign in");
        _tablet.IsOnline = false;
    }

    private IElement Form(VisitStopDto stop)
    {
        string name = Day.Planner!.Locations.Single(row => row.Stop == stop).Name;
        return _screen.FindAll("form").Single(form =>
            form.QuerySelector("button")?.GetAttribute("aria-label") is { } label &&
            (label == $"Move {name}" || label == $"Schedule {name}"));
    }

    private async Task MoveAsync(VisitStopDto stop, string day)
    {
        await Form(stop).QuerySelector("select")!.ChangeAsync(day);
        await Form(stop).SubmitAsync();
    }
}

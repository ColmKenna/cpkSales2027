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
///     A rep who puts today's visits in sequence without a connection. It is Monday 28 December. At the last Sync, they had
///     Harbour Chemist (2) and Old Mill Stores (3) in Arklow today, and then Murphy's (1) in Rathdrum. Keogh's (4) in
///     Arklow is on Tuesday.
/// </summary>
public sealed class OfflineSequenceTests : TabletTestBase
{
    private static readonly DateOnly Today = new(2026, 12, 28);
    private SequenceBook Sequences => _app.Services.GetRequiredService<SequenceBook>();

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _tablet.Day = rep => Of(rep, _tablet.Clock.GetUtcNow());
        await ClickAsync("Sign in");
        _tablet.IsOnline = false;
    }

    [Fact]
    public async Task Should_SendTheWholeSequenceAtTheNextSync_When_TheRepMovesVisitsUpAndDown()
    {
        Assert.Equal(["1. Harbour Chemist", "2. Old Mill Stores", "3. Murphy's Pharmacy"], Listed());
        Assert.Equal(["Arklow, Wicklow", "Rathdrum, Wicklow"], Towns());
        Assert.Contains("Use Move up and Move down to choose your visit sequence.", Text("#today"));
        Assert.True(Button("Move up", "Move up Harbour Chemist").HasAttribute("disabled"));
        Assert.True(Button("Move down", "Move down Murphy's Pharmacy").HasAttribute("disabled"));
        Names.AssertStartWithTheirText(_screen);

        // A visit goes between those of another town, which is then there twice. The browser takes the focus from a button
        // that moves, so the app puts it back.
        int focused = FocusCalls();
        await ClickAsync("Move up", "Move up Murphy's Pharmacy");
        Assert.Equal(["1. Harbour Chemist", "2. Murphy's Pharmacy", "3. Old Mill Stores"], Listed());
        Assert.Equal(["Arklow, Wicklow", "Rathdrum, Wicklow", "Arklow, Wicklow"], Towns());
        Assert.Equal(
            "Murphy's Pharmacy is now visit 2 of 3. It is saved on this tablet, and goes at your next Sync.", Text("#visit-moved"));
        Assert.Equal(focused + 1, FocusCalls());
        await ClickAsync("Move down", "Move down Harbour Chemist");
        string[] chosen = ["1. Murphy's Pharmacy", "2. Harbour Chemist", "3. Old Mill Stores"];
        Assert.Equal(chosen, Listed());
        Assert.Equal(focused + 2, FocusCalls());

        // Only the last one is kept. The Planner has the same sequence, and it is still there after the app was closed.
        CapturedSequence sequence = Assert.Single(Sequences.All);
        Assert.Single(_tablet.Files("sequences"));
        Assert.Contains("1 Visit sequence is not sent yet", Text("#unsent"));
        Assert.Equal([1, 2, 3], Day.Planner!.On(Today).Select(stop => stop.Location.Id));
        await RestartAsync("#today");
        Assert.Equal(chosen, Listed());

        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        (string path, JsonElement sent) = Assert.Single(_tablet.OthersSent);
        Assert.Equal("/api/v1/staff/rep/home/sequence", path);
        Assert.Equal("2026-12-28", sent.GetProperty("day").GetString());
        Assert.Equal(sequence.SnapshotId, sent.GetProperty("captured").GetProperty("snapshotId").GetGuid());
        Assert.Equal([1, 2, 3], sent.GetProperty("stops").EnumerateArray().Select(stop => stop.GetProperty("locationId").GetInt32()));
        Assert.Contains("1 Visit sequence sent.", Day.Message!.Text);

        // From now on the server's word counts, which this one leaves as it was.
        Assert.Equal(["1. Harbour Chemist", "2. Old Mill Stores", "3. Murphy's Pharmacy"], Listed());
        Assert.Empty(_screen.FindAll("#visit-moved"));
        await GoAsync(Sequences.All.Single().Page);
        Assert.Equal("Visit sequence for Monday 28 December", Text("h1"));
        await ClickAsync("Open on website");
        Assert.Equal(["https://website.test/rep/home"], _tablet.Opened);
    }

    [Fact]
    public async Task Should_KeepShowingTheSequence_When_ItWasSentButTheDayCouldNotBeDownloaded()
    {
        await ClickAsync("Move up", "Move up Murphy's Pharmacy");
        (_tablet.IsOnline, _tablet.ApiStatus) = (true, HttpStatusCode.InternalServerError);

        await ClickAsync("Sync");

        Assert.Equal(WorkState.Sent, Sequences.All.Single().State);
        Assert.Equal(["1. Harbour Chemist", "2. Murphy's Pharmacy", "3. Old Mill Stores"], Listed());
    }

    [Fact]
    public async Task Should_ShowTheWebsitesSequence_When_TheRepChoseAnotherOneThereLater()
    {
        await ClickAsync("Move up", "Move up Murphy's Pharmacy");
        (_tablet.IsOnline, _tablet.ApiStatus, _tablet.Changes) = (true, HttpStatusCode.InternalServerError, ["SequencedLater"]);

        await ClickAsync("Sync");

        Assert.Equal(["1. Harbour Chemist", "2. Old Mill Stores", "3. Murphy's Pharmacy"], Listed());
        await GoAsync(Sequences.All.Single().Page);
        Assert.Contains("You chose another sequence on the website after this", Text(".notice"));
    }

    [Fact]
    public async Task Should_JoinTheEndOfItsTown_When_AVisitMovesToTodayAfterTheRepChoseTheSequence()
    {
        await ClickAsync("Move up", "Move up Murphy's Pharmacy");
        await ClickAsync("Move up", "Move up Murphy's Pharmacy");
        _tablet.Clock.Advance(TimeSpan.FromMinutes(1));
        await GoAsync("planner");
        await MoveAsync("Keogh's", "2026-12-28");
        await MoveAsync("Harbour Chemist", "2026-12-29");
        await GoAsync("");

        Assert.Equal(["1. Murphy's Pharmacy", "2. Old Mill Stores", "3. Keogh's"], Listed());
        Assert.Contains("Not today any more", Text("#today"));
        Assert.Contains("Moved to Tuesday 29 December", Text("#today"));

        // The next one has the visits that are there now. The moves go first.
        await ClickAsync("Move up", "Move up Keogh's");
        Assert.Equal(["1. Murphy's Pharmacy", "2. Keogh's", "3. Old Mill Stores"], Listed());
        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        Assert.Equal(["visit-moves", "visit-moves", "sequence"], _tablet.OthersSent.Select(sent => sent.Path.Split('/')[^1]));
        Assert.Equal(
            [1, 4, 3], _tablet.OthersSent[^1].Work.GetProperty("stops").EnumerateArray().Select(stop => stop.GetProperty("locationId").GetInt32()));
    }

    [Fact]
    public async Task Should_KeepTheSequenceOfTheLastSync_When_TheRepDeletesTheirsOrItCantBeSaved()
    {
        await ClickAsync("Move up", "Move up Murphy's Pharmacy");
        await GoAsync(Sequences.All.Single().Page);
        Assert.Equal(
            ["Harbour Chemist, Arklow", "Murphy's Pharmacy, Rathdrum", "Old Mill Stores, Arklow"],
            _screen.FindAll("main ol li").Select(stop => stop.TextContent.Trim()));
        await ClickAsync("Delete");
        await ClickAsync("Delete the Visit sequence");
        await GoAsync("");
        string[] before = ["1. Harbour Chemist", "2. Old Mill Stores", "3. Murphy's Pharmacy"];
        Assert.Equal(before, Listed());

        _tablet.FillUp("sequences");
        await ClickAsync("Move up", "Move up Murphy's Pharmacy");
        Assert.StartsWith("The sequence is not saved. The tablet may be full.", Text("#today [role=alert]"));
        Assert.Equal(before, Listed());
        Assert.Empty(Sequences.All);
    }

    [Fact]
    public async Task Should_PutTheNewDayInSequence_When_TheLastSyncWasYesterday()
    {
        _tablet.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 28, 20, 0, 0, TimeSpan.Zero));
        await ClickAsync("Move up", "Move up Murphy's Pharmacy");
        await GoAsync("planner");
        await MoveAsync("Murphy's Pharmacy", "2026-12-29");
        await GoAsync("");
        _tablet.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 29, 7, 0, 0, TimeSpan.Zero));
        await GoAsync("planner");
        await GoAsync("");

        Assert.Equal(["1. Keogh's", "2. Murphy's Pharmacy"], Listed("#added"));
        await ClickAsync("Move down", "Move down Keogh's");
        Assert.Equal(["1. Murphy's Pharmacy", "2. Keogh's"], Listed("#added"));
        Assert.Equal([Today, Today.AddDays(1)], Sequences.Unsent.Select(sequence => sequence.Day).Order());

        // What was planned for the day of the last Sync stays as it was then.
        Assert.Equal(["1. Harbour Chemist", "2. Old Mill Stores", "3. Murphy's Pharmacy"], Listed());
        Assert.Empty(_screen.FindAll("#today button"));
    }

    [Fact]
    public async Task Should_KeepAVisitThatWasMadeInItsPlace_When_OthersMove()
    {
        _tablet.IsOnline = true;
        _tablet.Day = rep =>
        {
            RepSnapshot day = Of(rep, _tablet.Clock.GetUtcNow());
            return day.Plan(new VisitStopDto(2), stop => stop with { Visits = [stop.Visits[0] with { State = "Done" }] }) with
            {
                Today = day.Today with
                {
                    Visits = [day.Today.Visits[0] with { MadeAt = day.TakenAt }, .. day.Today.Visits[1..]]
                }
            };
        };
        await ClickAsync("Sync");

        Assert.Contains("Done", Text("#today li"));
        Assert.DoesNotContain(_screen.FindAll("button"), button => button.GetAttribute("aria-label")?.EndsWith("Harbour Chemist") == true);
        await ClickAsync("Move up", "Move up Old Mill Stores");
        Assert.Equal(["1. Old Mill Stores", "2. Harbour Chemist", "3. Murphy's Pharmacy"], Listed());
    }

    private static RepSnapshot Of(string rep, DateTimeOffset at)
    {
        RepSnapshot day = Days.Of(rep, at);
        TownDto rathdrum = day.Locations.Single(location => location.Match.Id == 1).Town,
            arklow = day.Locations.Single(location => location.Match.Id == 3).Town;
        TodaysVisitDto murphys = day.Today.Visits[0];
        PlannedVisitDto scheduled = day.Planner.Locations.Single(stop => stop.Location.Id == 1).Visits[0];
        SnapshotLocation mill = day.Locations.Single(location => location.Match.Id == 3);
        return day.Plan(_ =>
        [
            Planned(1, "Murphy's Pharmacy", rathdrum, Today),
            Planned(2, "Harbour Chemist", arklow, Today),
            Planned(3, "Old Mill Stores", arklow, Today),
            Planned(4, "Keogh's", arklow, Today.AddDays(1))
        ]) with
        {
            Locations = [.. day.Locations, mill with { Match = mill.Match with { Id = 4, Name = "Keogh's" } }],
            Today = day.Today with
            {
                Visits =
                [
                    murphys with { LocationId = 2, Location = "Harbour Chemist", Town = arklow },
                    murphys with { LocationId = 3, Location = "Old Mill Stores", Town = arklow },
                    murphys
                ]
            }
        };

        PlannedLocationDto Planned(int id, string name, TownDto town, DateOnly on) =>
            Days.Stop(id, name, "Murphy Group", town, 30, scheduled with { Id = 60 + id, ScheduledOn = on });
    }

    private int FocusCalls() =>
        _app.JSInterop.Invocations.Count(call => call.Identifier.EndsWith("focus", StringComparison.Ordinal));

    /// <summary>The visits of today with their numbers.</summary>
    private string[] Listed(string section = "#today") =>
    [
        .. _screen.FindAll($"{section} ol.visits > li")
            .Select(visit => $"{visit.FirstChild!.TextContent.Trim()} {visit.QuerySelector("a")!.TextContent}")
    ];

    private string[] Towns() => [.. _screen.FindAll("#today h3").Select(town => town.TextContent)];

    private async Task MoveAsync(string name, string day)
    {
        IElement form = _screen.FindAll("form").Single(form => form.QuerySelector("button")?.GetAttribute("aria-label") == $"Move {name}");
        await form.QuerySelector("select")!.ChangeAsync(day);
        await form.SubmitAsync();
    }
}

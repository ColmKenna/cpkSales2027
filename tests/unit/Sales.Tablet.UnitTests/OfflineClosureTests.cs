using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Visits;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.UnitTests;

/// <summary>
///     Temporary closures that a rep records without a connection. It is Monday 28 December, and Murphy's (1) has a visit
///     today that is due by Saturday 2 January.
/// </summary>
public sealed class OfflineClosureTests : TabletTestBase
{
    private const string Path = "/api/v1/staff/rep/locations/1/captured-closures";
    private static readonly DateOnly Today = new(2026, 12, 28);

    private ClosureBook Closures => _app.Services.GetRequiredService<ClosureBook>();

    [Fact]
    public async Task Should_CloseTheLocationHereAndSendItAtTheNextSync_When_TheRepRecordsAClosureOffline()
    {
        await GoOfflineAsync();
        await GoAsync("locations/1");
        Assert.Contains("None recorded.", Text("#closure"));
        await CloseAsync("2026-12-28", "2026-12-30");

        Assert.Equal("The closure was saved.", Text("#closure [role=status]"));
        Assert.Contains("Closed until 30 Dec 2026", Text("#closure"));
        Assert.Contains("by you", Text("#closure"));
        Assert.Equal("Closed until 30 Dec 2026", _screen.Find(".alert-warning strong").TextContent);
        Assert.Empty(DaysOf(1));
        string[] shut = [.. _screen.FindAll("#planned option[disabled]").Select(option => option.TextContent)];
        Assert.Equal(
            ["Monday 28 December", "Tuesday 29 December", "Wednesday 30 December"], shut.Select(day => day.Split(':')[0]));
        Assert.All(shut, day => Assert.EndsWith("The Location is temporarily closed on this day.", day));

        // It is still there after the app was closed.
        await RestartAsync("#today");
        CapturedClosure closure = Assert.Single(Closures.Unsent);
        Assert.Contains("1 Temporary closure is not sent yet", Text("#unsent"));
        await GoAsync(closure.Page);
        Assert.Equal("Temporary closure: 28 Dec 2026 to 30 Dec 2026", Text("h1"));
        Assert.Contains("Before No closure Now 28 Dec 2026 to 30 Dec 2026", Details());

        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        (string path, JsonElement sent) = Assert.Single(_tablet.OthersSent);
        Assert.Equal(Path, path);
        Assert.Equal((("2026-12-28", "2026-12-30"), null), (DaysIn(sent, "closure"), DaysIn(sent, "seen")));
        Assert.Equal(closure.SnapshotId, sent.GetProperty("captured").GetProperty("snapshotId").GetGuid());
        Assert.Contains("1 Temporary closure sent.", Day.Message!.Text);

        // From now on the server's word counts, which has no closure in this test.
        await GoAsync("locations/1");
        Assert.Contains("None recorded.", Text("#closure"));
        Assert.Equal([Today], DaysOf(1));
    }

    [Fact]
    public async Task Should_SendOnlyTheLastDays_When_TheRepChangesThemBeforeASync()
    {
        await GoOfflineAsync();
        await GoAsync("locations/1");
        await CloseAsync("2026-12-28", "2026-12-30");
        await CloseAsync("2026-12-29", "2027-01-04");

        CapturedClosure closure = Assert.Single(Closures.All);
        Assert.Equal((new ClosedDaysDto(Today.AddDays(1), new(2027, 1, 4)), null), (closure.Days, closure.Seen));
        Assert.Contains("Will be closed from 29 Dec 2026 until 4 Jan 2027", Text("#closure"));

        // Today is open again, so the visit is back on it.
        Assert.Equal([Today], DaysOf(1));

        await ClickAsync("Cancel this closure");
        Assert.Equal("The closure was ended.", Text("#closure [role=status]"));
        Assert.Contains("None recorded.", Text("#closure"));
        Assert.Empty(Closures.All);
        Assert.Empty(_tablet.Files("closures"));
    }

    [Fact]
    public async Task Should_SendTheReopeningBeforeTheMove_When_TheRepMovesAVisitToADayThatWasClosed()
    {
        ClosedDaysDto known = new(Today.AddDays(-4), Today.AddDays(3));
        CloseMurphys(known);
        await GoOfflineAsync();
        await GoAsync("locations/1");
        await ClickAsync("It is open again");

        Assert.Empty(_screen.FindAll(".alert-warning"));
        Assert.Contains("None recorded.", Text("#closure"));
        _tablet.Clock.Advance(TimeSpan.FromMinutes(1));
        await MoveAsync("2026-12-29");
        Assert.Equal([Today.AddDays(1)], DaysOf(1));

        // The move needs the day to be open, so that is kept when the rep closes the Location again.
        _tablet.Clock.Advance(TimeSpan.FromMinutes(1));
        await CloseAsync("2026-12-31", "2026-12-31");
        Assert.Equal([Today.AddDays(1)], DaysOf(1));

        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        Assert.Equal(
            [Path, "/api/v1/staff/rep/locations/1/visit-moves", Path], _tablet.OthersSent.Select(sent => sent.Path));
        Assert.Equal((null, ("2026-12-24", "2026-12-31")),
            (DaysIn(_tablet.OthersSent[0].Work, "closure"), DaysIn(_tablet.OthersSent[0].Work, "seen")));
        Assert.Equal((("2026-12-31", "2026-12-31"), null),
            (DaysIn(_tablet.OthersSent[2].Work, "closure"), DaysIn(_tablet.OthersSent[2].Work, "seen")));
    }

    [Fact]
    public async Task Should_TakeTheVisitOffItsNewDay_When_TheRepClosesTheLocationAfterMovingIt()
    {
        await GoOfflineAsync();
        await GoAsync("locations/1");
        await MoveAsync("2026-12-30");
        _tablet.Clock.Advance(TimeSpan.FromMinutes(1));

        await CloseAsync("2026-12-30", "2026-12-31");

        Assert.Empty(DaysOf(1));
        await GoAsync("planner");
        Assert.Contains("Murphy's Pharmacy", Text("#no-day"));
        Assert.Contains("Will be closed from 30 Dec 2026 until 31 Dec 2026", Text("#no-day"));
    }

    [Fact]
    public async Task Should_SayWhatIsWrong_When_TheDaysCannotBeSaved()
    {
        await GoOfflineAsync();
        await GoAsync("locations/1");
        Assert.Equal("2026-12-28", _screen.Find("#closure-start").GetAttribute("value"));

        await ClickAsync("Save closure");
        Assert.Equal("Enter the first and the last day closed.", Text("#closure-problem"));
        await CloseAsync("2026-12-30", "2026-12-29");
        Assert.Equal("The last day closed can't be before the first.", Text("#closure-problem"));
        IElement end = _screen.Find("#closure-end");
        Assert.Equal(("2026-12-29", "true", "closure-problem"),
            (end.GetAttribute("value"), end.GetAttribute("aria-invalid"), end.GetAttribute("aria-describedby")));
        Assert.Empty(Closures.All);

        await CloseAsync("2026-12-30", "2026-12-30");
        await ClickAsync("Cancel this closure");
        _tablet.FillUp("closures");
        await CloseAsync("2026-12-30", "2026-12-31");
        Assert.StartsWith("The closure is not saved. The tablet may be full.", Text("#closure-problem"));
        Assert.Contains("None recorded.", Text("#closure"));
        Assert.Equal("2026-12-31", _screen.Find("#closure-end").GetAttribute("value"));
    }

    [Theory]
    [InlineData("ClosureChanged", "changed or ended this Location's temporary closure since your last Sync", false)]
    [InlineData("LocationClosed", "so it changed nothing", false)]
    [InlineData("LocationReassigned", "no longer yours", true)]
    public async Task Should_ExplainIt_When_SomethingChangedSinceTheLastSync(string change, string expected, bool counts)
    {
        await GoOfflineAsync();
        await GoAsync("locations/1");
        await CloseAsync("2026-12-28", "2026-12-30");
        (_tablet.IsOnline, _tablet.Changes, _tablet.ApiStatus) = (true, [change], System.Net.HttpStatusCode.InternalServerError);

        await ClickAsync("Sync");

        Assert.Equal(WorkState.Sent, Assert.Single(Closures.All).State);
        Assert.Equal(counts, _screen.FindAll("#closure strong").Any(text => text.TextContent == "Closed until 30 Dec 2026"));
        await GoAsync(Closures.All.Single().Page);
        Assert.Contains(expected, _screen.Find(".notice").TextContent);
    }

    [Fact]
    public async Task Should_BeOpen_When_TheLastDayIsOver()
    {
        _tablet.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 28, 20, 0, 0, TimeSpan.Zero));
        CloseMurphys(new ClosedDaysDto(Today, Today));
        await GoOfflineAsync();
        await GoAsync("locations/1");
        Assert.Contains("Closed until 28 Dec 2026", Text("#closure"));

        _tablet.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 29, 7, 0, 0, TimeSpan.Zero));
        await GoAsync("");
        await GoAsync("locations/1");

        Assert.Contains("None recorded.", Text("#closure"));
        Assert.Empty(_screen.FindAll(".alert-warning"));
    }

    private void CloseMurphys(ClosedDaysDto days) => _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow())
        .With(1, shop => shop with { Closure = days })
        .Plan(new VisitStopDto(1), stop => stop with { Closure = days, Visits = [stop.Visits[0] with { ScheduledOn = null }] });

    private DateOnly[] DaysOf(int location) => [.. Day.Planner!.Locations.Single(stop => stop.Stop == new VisitStopDto(location)).Days];

    private static (string?, string?)? DaysIn(JsonElement sent, string name) =>
        sent.TryGetProperty(name, out JsonElement days) && days.ValueKind == JsonValueKind.Object
            ? (days.GetProperty("startsOn").GetString(), days.GetProperty("endsOn").GetString())
            : null;

    private string Details() => string.Join(' ', _screen.FindAll("dl.summary > *").Select(part => part.TextContent.Trim()));

    private async Task GoOfflineAsync()
    {
        await ClickAsync("Sign in");
        _tablet.IsOnline = false;
    }

    private async Task CloseAsync(string first, string last)
    {
        await _screen.Find("#closure-start").ChangeAsync(first);
        await _screen.Find("#closure-end").ChangeAsync(last);
        await ClickAsync("Save closure");
    }

    private async Task MoveAsync(string day)
    {
        await _screen.Find("#planned select").ChangeAsync(day);
        await _screen.Find("#planned form").SubmitAsync();
    }
}

using System.Net;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.Visits;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.UnitTests;

/// <summary>
///     What a rep decides without a connection about visits that nobody made in time. It is Monday 28 December, so the digest
///     is from Sunday 27 December. Harbour Chemist (2) has visit 62, which was due on Friday and has no day. Quay Vets (40)
///     is somebody else's now, and visit 71 there was due a fortnight before. Visit 72 at Murphy's (1) is kept overdue.
/// </summary>
public sealed class OfflineCycleEndTests : TabletTestBase
{
    private static readonly DateOnly Sunday = new(2026, 12, 27);
    private static readonly TownDto Arklow = new(2, "Arklow", "Wicklow", "East");

    private DecisionBook Decisions => _app.Services.GetRequiredService<DecisionBook>();

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()) with
        {
            CycleEnd = new CycleEndDigestDto(
                Sunday.AddDays(1),
                Sunday,
                [
                    Ended(71, 40, "Quay Vets", Sunday.AddDays(-14)) with { IsLeft = true },
                    Ended(62, 2, "Harbour Chemist", Sunday.AddDays(-2))
                ],
                [Ended(72, 1, "Murphy's Pharmacy", Sunday.AddDays(-7)) with { Decision = "KeepOverdue" }])
        };
        await ClickAsync("Sign in");
        _tablet.IsOnline = false;
    }

    [Fact]
    public async Task Should_TakeTheVisitOffTheListsAndSendTheDecision_When_TheRepMarksItMissedOffline()
    {
        Assert.Equal("2 visits were not made in time.", Text("#cycle-end strong"));
        Assert.Contains("Harbour Chemist", Text("#upcoming"));
        await GoAsync("cycle-end");
        Assert.Equal(["Ended this week", "Still open"], _screen.FindAll(".missed-visits h2").Select(heading => heading.TextContent));
        Assert.Contains("Handover", Text("#visit-71"));
        Assert.Empty(_screen.FindAll("#reason-62"));

        await ChooseAsync(62, "Missed");
        await _screen.Find("#reason-62").ChangeAsync(" Owner away ");
        await _screen.Find(".missed-visits").SubmitAsync();

        Assert.Equal("Saved for 1 visit.", Text(".alert-success[role=status]"));
        Assert.Empty(_screen.FindAll("#visit-62"));
        Assert.Contains("Missed: Owner away", Text("#decided"));
        await GoAsync("");
        Assert.Equal("1 visit was not made in time.", Text("#cycle-end strong"));
        Assert.DoesNotContain("Harbour Chemist", Text("#upcoming"));
        await GoAsync("planner");
        Assert.DoesNotContain("Harbour Chemist", Text("#no-day"));
        await GoAsync("locations/2");
        Assert.DoesNotContain("Visit due:", _screen.Markup);

        // It is still there after the app was closed.
        await RestartAsync("#today");
        CapturedDecision decision = Assert.Single(Decisions.Unsent);
        Assert.Contains("1 Visit decision is not sent yet", Text("#unsent"));
        await GoAsync(decision.Page);
        Assert.Equal("Missed: visit due by Fri 25 Dec 2026", Text("h1"));

        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        (string path, JsonElement sent) = Assert.Single(_tablet.OthersSent);
        Assert.Equal("/api/v1/staff/rep/cycle-end/visits/62/captured-decisions", path);
        Assert.Equal(("Missed", "Owner away", decision.SnapshotId), (sent.GetProperty("decision").GetString(),
            sent.GetProperty("reason").GetString(), sent.GetProperty("captured").GetProperty("snapshotId").GetGuid()));
        Assert.Contains("1 Visit decision sent.", Day.Message!.Text);

        // From now on the server's word counts, which still waits for a decision in this test.
        await GoAsync("");
        Assert.Equal("2 visits were not made in time.", Text("#cycle-end strong"));
    }

    [Fact]
    public async Task Should_DecideAboutAllOfThem_When_TheRepPressesOneButton()
    {
        await GoAsync("cycle-end");
        await ChooseAsync(71, "Missed");
        await _screen.Find("#reason-71").ChangeAsync("Closed for the winter");

        await ClickAsync("Mark all 2 as missed");

        Assert.Equal("Saved for 2 visits.", Text(".alert-success[role=status]"));
        Assert.Contains("No visits are waiting for your decision.", _screen.Markup);
        Assert.Equal([(62, null), (71, "Closed for the winter")],
            Decisions.All.OrderBy(decision => decision.VisitId).Select(decision => (decision.VisitId, decision.Reason)));
        await GoAsync("");
        Assert.Empty(_screen.FindAll("#cycle-end"));
    }

    [Fact]
    public async Task Should_SendOnlyTheLastDecision_When_TheRepChangesTheirMind()
    {
        await GoAsync("cycle-end");
        await ClickAsync("Keep all 2 overdue");
        await DecideOtherwiseAsync("Harbour Chemist");
        Assert.True(Assert.Single(Decisions.All, decision => decision.VisitId == 62).IsMissed);
        await DecideOtherwiseAsync("Harbour Chemist");
        Assert.False(Assert.Single(Decisions.All, decision => decision.VisitId == 62).IsMissed);

        // The server knows already that this one is kept overdue.
        await DecideOtherwiseAsync("Murphy's Pharmacy");
        Assert.True(Assert.Single(Decisions.All, decision => decision.VisitId == 72).IsMissed);
        await DecideOtherwiseAsync("Murphy's Pharmacy");
        Assert.DoesNotContain(Decisions.All, decision => decision.VisitId == 72);

        Assert.Equal(2, _tablet.Files("decisions").Length);
    }

    [Fact]
    public async Task Should_ShowTheNewDay_When_TheRepMovesAVisitThatTheyKeep()
    {
        await GoAsync("cycle-end");
        await ChooseAsync(62, "KeepOverdue");
        await _screen.Find(".missed-visits").SubmitAsync();
        await GoAsync("planner");
        await _screen.Find("#no-day select").ChangeAsync("2026-12-29");
        await _screen.Find("#no-day form").SubmitAsync();
        await ClickAsync("Schedule it anyway");

        await GoAsync("cycle-end");

        Assert.Contains("Due by Fri 25 Dec 2026 · Scheduled for Tuesday 29 December", Text("#decided"));
    }

    [Fact]
    public async Task Should_LeaveTheVisitOut_When_TheRepRecordsAVisitThere()
    {
        CallBook calls = _app.Services.GetRequiredService<CallBook>();
        CapturedCall call = calls.Start(Day.Snapshot!, Day.Snapshot!.FindLocation(2)!);
        (call.Channel, call.PitchNotes) = (CapturedCall.Phone, "Ring back");
        await _screen.InvokeAsync(() => calls.FinishAsync(call));
        Assert.Equal("2 visits were not made in time.", Text("#cycle-end strong"));

        CapturedCall visit = calls.Start(Day.Snapshot!, Day.Snapshot!.FindLocation(2)!);
        (visit.Channel, visit.PitchNotes) = (CapturedCall.InPerson, "New range");
        await _screen.InvokeAsync(() => calls.FinishAsync(visit));

        Assert.Equal("1 visit was not made in time.", Text("#cycle-end strong"));
        await GoAsync("cycle-end");
        Assert.Empty(_screen.FindAll("#visit-62"));
    }

    [Fact]
    public async Task Should_SayWhatIsWrong_When_NothingCanBeSaved()
    {
        await GoAsync("cycle-end");
        await _screen.Find(".missed-visits").SubmitAsync();
        Assert.Equal("Choose what happens to at least one visit.", Text("#problem"));

        await ChooseAsync(62, "Missed");
        await _screen.Find("#reason-62").ChangeAsync(new string('a', 201));
        await _screen.Find(".missed-visits").SubmitAsync();
        Assert.Equal("Nothing was saved. A reason can have at most 200 characters.", Text("#problem"));

        await _screen.Find("#reason-62").ChangeAsync("Owner away");
        await DecideOtherwiseAsync("Murphy's Pharmacy");
        await DecideOtherwiseAsync("Murphy's Pharmacy");
        _tablet.FillUp("decisions");
        await _screen.Find(".missed-visits").SubmitAsync();
        Assert.Equal("1 visit could not be saved. The tablet may be full. Free some space and decide again.", Text("#problem"));
        Assert.Equal("Owner away", _screen.Find("#reason-62").GetAttribute("value"));
        Assert.Empty(Decisions.All);
    }

    [Fact]
    public async Task Should_ExplainIt_When_SomethingElseHappenedToTheVisit()
    {
        await GoAsync("cycle-end");
        await ChooseAsync(62, "Missed");
        await _screen.Find(".missed-visits").SubmitAsync();
        (_tablet.IsOnline, _tablet.Changes, _tablet.ApiStatus) = (true, ["VisitSettled"], HttpStatusCode.InternalServerError);

        await ClickAsync("Sync");

        Assert.NotEmpty(_screen.FindAll("#visit-62"));
        CapturedDecision decision = Assert.Single(Decisions.All);
        Assert.Equal(WorkState.Sent, decision.State);
        await GoAsync(decision.Page);
        Assert.Contains("Something else had happened to the visit by then", _screen.Find(".notice").TextContent);
        await ClickAsync("Open on website");
        Assert.Equal(["https://website.test/rep/cycle-end"], _tablet.Opened);
    }

    private static EndedVisitDto Ended(int id, int location, string name, DateOnly endsOn) =>
        new(id, new LocationDto(location, name, Arklow), "Byrne Ltd", endsOn, null, null, false, null, null);

    private Task ChooseAsync(int visit, string decision) =>
        _screen.Find($"#visit-{visit} input[value={decision}]").ChangeAsync(decision);

    /// <summary>Presses the button of a visit that was decided about.</summary>
    private Task DecideOtherwiseAsync(string location) => _screen.FindAll("#decided form")
        .Single(form => form.QuerySelector("button")!.TextContent.Contains(location, StringComparison.Ordinal)).SubmitAsync();
}

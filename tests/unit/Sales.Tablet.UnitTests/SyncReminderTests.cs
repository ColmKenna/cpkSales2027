using System.Net;
using AngleSharp.Dom;
using Bunit;
using Sales.Tablet.Core.Calls;

namespace Sales.Tablet.UnitTests;

/// <summary>
///     When the app reminds a rep to Sync. Their day has one visit, at location 1. Location 2 is only overdue.
/// </summary>
public sealed class SyncReminderTests : TabletTestBase
{
    private const string LastVisit = "That was your last visit today.";
    private const string Connection = "You have a connection.";
    private const string LaterWork = "Your visits for today are done.";

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        await ClickAsync("Sign in");
    }

    [Fact]
    public async Task Should_RemindAndSync_When_TheLastVisitIsSaved()
    {
        await SaveCallAsync(2);
        AssertNoReminder();

        await SaveCallAsync(1);
        AssertReminder(LastVisit);
        Assert.Contains("2 Calls are not sent yet.", Reminder!.TextContent);

        // It stays wherever the rep goes.
        await GoAsync("locations");
        AssertReminder(LastVisit);

        await ClickAsync("Sync now");
        AssertNoReminder();
        Assert.Equal(2, _tablet.CallsSaved.Count);
    }

    [Fact]
    public async Task Should_CountOnlyAnInPersonCall_When_DecidingWhetherAVisitWasMade()
    {
        await SaveCallAsync(1, "Phone");
        AssertNoReminder();

        await SaveCallAsync(1);
        AssertReminder(LastVisit);
    }

    [Fact]
    public async Task Should_WaitForTheLastOne_When_VisitsAreMadeInAnotherSequence()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow())
            .Plan(new VisitStopDto(2, null), stop => stop with
            {
                Visits = [stop.Visits[0] with { ScheduledOn = Day.Today, NeedsDay = false }]
            });
        await ClickAsync("Sync");

        await SaveCallAsync(2);
        AssertNoReminder();

        await SaveCallAsync(1);
        AssertReminder(LastVisit);
    }

    [Fact]
    public async Task Should_NotRemind_When_ASavedCallIsOnlyCorrected()
    {
        await SaveCallAsync(1);
        await ClickAsync("Not now");
        _tablet.Clock.Advance(TimeSpan.FromHours(2));

        await ClickAsync("Edit Call");
        await ClickAsync("Save Call");
        await ClickAsync("Save Call");

        Assert.Single(Day.Calls.Ready);
        AssertNoReminder();
    }

    [Fact]
    public async Task Should_RemindAtMostOnceAnHour_When_WorkIsSavedAfterTheLastVisit()
    {
        await SaveCallAsync(1);
        await ClickAsync("Not now");
        AssertNoReminder();

        _tablet.Clock.Advance(TimeSpan.FromMinutes(59));
        await SaveCallAsync(2);
        AssertNoReminder();

        _tablet.Clock.Advance(TimeSpan.FromMinutes(1));
        await SaveCallAsync(2);
        AssertReminder(LaterWork);
        await ClickAsync("Not now");

        _tablet.Clock.Advance(TimeSpan.FromMinutes(59));
        await SaveCallAsync(2);
        AssertNoReminder();
    }

    [Fact]
    public async Task Should_RemindAtMostOnceAnHour_When_TheConnectionComesBack()
    {
        await SaveCallAsync(2);
        await ReconnectAfterAsync(TimeSpan.Zero);
        AssertReminder(Connection);
        await ClickAsync("Not now");

        await ReconnectAfterAsync(TimeSpan.FromMinutes(59));
        AssertNoReminder();

        await ReconnectAfterAsync(TimeSpan.FromMinutes(1));
        AssertReminder(Connection);
    }

    [Fact]
    public async Task Should_NotTakeAnotherNetworkForANewConnection_When_ThereWasOneAlready()
    {
        await SaveCallAsync(2);

        _tablet.IsOnline = true;

        AssertNoReminder();
    }

    [Fact]
    public async Task Should_OfferToSyncOnceThatWorks_When_TheLastVisitWasOutOfRange()
    {
        _tablet.IsOnline = false;
        await SaveCallAsync(1);
        AssertReminder(LastVisit);
        Assert.Contains("Sync when you have a connection.", Reminder!.TextContent);
        Assert.DoesNotContain(_screen.FindAll("button"), button => button.TextContent == "Sync now");
        await ClickAsync("Not now");

        // The other reminder doesn't use up this one's hour.
        _tablet.IsOnline = true;
        AssertReminder(Connection);
        await ClickAsync("Sync now");
        AssertNoReminder();
    }

    [Fact]
    public async Task Should_HideThatThereIsAConnection_When_ItIsLostAgain()
    {
        await SaveCallAsync(2);
        await ReconnectAfterAsync(TimeSpan.Zero);

        _tablet.IsOnline = false;
        AssertNoReminder();

        _tablet.IsOnline = true;
        AssertReminder(Connection);
    }

    [Fact]
    public async Task Should_RemindOnceAnHour_When_TheAppIsStartedWithAConnection()
    {
        _tablet.IsOnline = false;
        await SaveCallAsync(2);
        await RestartAsync();
        AssertNoReminder();

        // The connection comes back while the app is closed.
        await _app.DisposeAsync();
        _tablet.IsOnline = true;
        await RestartAsync();
        AssertReminder(Connection);

        await RestartAsync();
        AssertNoReminder();

        _tablet.Clock.Advance(TimeSpan.FromHours(1));
        await RestartAsync();
        AssertReminder(Connection);
    }

    [Fact]
    public async Task Should_StayQuiet_When_NothingWaitsToBeSent()
    {
        await ReconnectAfterAsync(TimeSpan.Zero);
        AssertNoReminder();

        // A Sync would not send it.
        await StartCallAsync(2, "Phone");
        await ReconnectAfterAsync(TimeSpan.Zero);
        AssertNoReminder();

        await SaveCallAsync(1);
        Assert.Contains("2 Calls are not sent yet, 1 of them still in progress.", Reminder!.TextContent);
    }

    [Fact]
    public async Task Should_NotOfferASync_When_OnlyRefusedWorkIsLeft()
    {
        await SaveCallAsync(2);
        _tablet.CallStatus = _ => HttpStatusCode.UnprocessableEntity;
        await ClickAsync("Sync");
        AssertNoReminder();

        await ReconnectAfterAsync(TimeSpan.Zero);

        AssertReminder(Connection);
        Assert.DoesNotContain(_screen.FindAll("button"), button => button.TextContent == "Sync now");
        Assert.Equal("sync", Reminder!.QuerySelector("a")!.GetAttribute("href"));
    }

    [Fact]
    public async Task Should_StayQuietUntilTheFirstSyncOfTheDay_When_WorkIsLeftFromYesterday()
    {
        await ClickAsync("Sign out");
        // Skip to 20:00 while signed out so Home doesn't render once for every minute of the setup.
        _tablet.Clock.Advance(TimeSpan.FromHours(12));
        await ClickAsync("Sign in");
        await SaveCallAsync(2);
        await GoAsync("");
        Assert.Contains("alert", Counter.ClassList);

        // Let the next Home timer tick see the following afternoon without replaying the night.
        _tablet.Clock.AdjustTime(_tablet.Clock.GetUtcNow().AddHours(20.5).AddMinutes(-1));
        _tablet.Clock.Advance(TimeSpan.FromMinutes(1));
        await ReconnectAfterAsync(TimeSpan.Zero);

        AssertNoReminder();
        _screen.WaitForAssertion(() => Assert.DoesNotContain("alert", Counter.ClassList));
    }

    [Fact]
    public async Task Should_HighlightTheCountOnHome_When_ItGetsLateWhileThePageIsOpen()
    {
        _tablet.Day = rep => Days.Of(rep, _tablet.Clock.GetUtcNow()) with { LateFrom = new TimeOnly(15, 30) };
        await ClickAsync("Sync");
        await StartCallAsync(2, "Phone");
        await GoAsync("");

        _tablet.Clock.Advance(new TimeSpan(7, 29, 0));
        Assert.DoesNotContain("alert", Counter.ClassList);

        _tablet.Clock.Advance(TimeSpan.FromMinutes(1));
        _screen.WaitForAssertion(() => Assert.Contains("alert", Counter.ClassList));
        AssertNoReminder();
    }

    private IElement? Reminder => _screen.FindAll("#sync-reminder").SingleOrDefault();
    private IElement Counter => _screen.Find("#unsent");

    private void AssertReminder(string reason) =>
        _screen.WaitForAssertion(() => Assert.Contains(reason, Reminder?.TextContent ?? ""));

    private void AssertNoReminder() => _screen.WaitForAssertion(() => Assert.Null(Reminder));

    // Each step runs on the screen's thread. If that is busy, the app would only look once the connection is back.
    private async Task ReconnectAfterAsync(TimeSpan time)
    {
        await _screen.InvokeAsync(() => _tablet.IsOnline = false);
        _tablet.Clock.Advance(time);
        await _screen.InvokeAsync(() => _tablet.IsOnline = true);
    }

    private async Task StartCallAsync(int location, string channel)
    {
        await GoAsync($"locations/{location}");
        await _screen.FindAll("button").First(button => button.TextContent is "Record a Call" or "Record another Call")
            .ClickAsync();
        await _screen.Find(channel == CapturedCall.Phone ? "#channel-phone" : "#channel-in-person").ChangeAsync(channel);
        await _screen.Find("#pitch-notes").InputAsync("Notes");
    }

    private async Task SaveCallAsync(int location, string channel = CapturedCall.InPerson)
    {
        await StartCallAsync(location, channel);
        if (channel == CapturedCall.InPerson)
            await ClickAsync("Save Call");
        await ClickAsync("Save Call");
    }
}

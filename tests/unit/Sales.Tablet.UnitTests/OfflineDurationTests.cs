using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Sales.Tablet.Core.Visits;

namespace Sales.Tablet.UnitTests;

/// <summary>
///     How long a visit takes, as a rep enters it without a connection. It is Monday 28 December, and the visit at Murphy's
///     (1) is today and usually takes 30 minutes.
/// </summary>
public sealed class OfflineDurationTests : TabletTestBase
{
    private const string Path = "/api/v1/staff/rep/locations/1/captured-durations";

    private DurationBook Durations => _app.Services.GetRequiredService<DurationBook>();

    [Fact]
    public async Task Should_FillTheDayAndSendTheMinutes_When_TheRepSetsThemOffline()
    {
        await GoOfflineAsync();
        Assert.Contains("45m of 7h 30m", Text("#days .today"));
        Assert.Contains("Minutes for this visit (usually 30)", _screen.Find("#days .today").TextContent);
        await SetMinutesAsync("90");

        Assert.Equal("Murphy's Pharmacy takes 1h 30m on Monday 28 December.", _screen.Find("#days [role=status]").TextContent);
        Assert.Contains("1h 45m of 7h 30m", Text("#days .today"));
        Assert.Equal("90", Entered());

        // It is still there after the app was closed.
        await RestartAsync("#today");
        Assert.Contains("1 Visit duration is not sent yet", Text("#unsent"));
        CapturedDuration duration = Assert.Single(Durations.Unsent);
        await GoAsync(duration.Page);
        Assert.Equal("1h 30m for the visit on Monday 28 December", Text("h1"));
        Assert.Contains("Usual time", Text("dl.summary"));

        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        (string path, JsonElement sent) = Assert.Single(_tablet.OthersSent);
        Assert.Equal((Path, 90), (path, sent.GetProperty("minutes").GetInt32()));
        JsonElement visit = Assert.Single(sent.GetProperty("visits").EnumerateArray());
        Assert.Equal(61, visit.GetProperty("id").GetInt32());
        Assert.Equal(JsonValueKind.Null, visit.GetProperty("minutes").ValueKind);
        Assert.Contains("1 Visit duration sent.", Day.Message!.Text);

        // From now on the server's word counts, which this one leaves as it was.
        await GoAsync("planner");
        Assert.Equal("", Entered());
    }

    [Fact]
    public async Task Should_SendOnlyTheLastMinutes_When_TheRepChangesThemAgain()
    {
        await GoOfflineAsync();
        await SetMinutesAsync("90");
        await SetMinutesAsync("60");
        Assert.Equal(60, Assert.Single(Durations.All).Minutes);

        await SetMinutesAsync("");

        Assert.Equal(
            "Murphy's Pharmacy takes its usual time on Monday 28 December.", _screen.Find("#days [role=status]").TextContent);
        Assert.Empty(Durations.All);
        Assert.Empty(_tablet.Files("durations"));
    }

    [Fact]
    public async Task Should_KeepTheMinutes_When_TheVisitMovesToAnotherDay()
    {
        await GoOfflineAsync();
        await SetMinutesAsync("90");

        await _screen.Find("#days .today select").ChangeAsync("2026-12-30");
        await _screen.Find("#days .today form").SubmitAsync();

        Assert.Equal("90", Entered());
        Assert.Contains("Takes 1h 30m", Text("#days"));
        Assert.Contains("1h 45m of 7h 30m", Text("#days"));
        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        Assert.Equal(
            [Path, "/api/v1/staff/rep/locations/1/visit-moves"], _tablet.OthersSent.Select(sent => sent.Path).Order());
    }

    [Theory]
    [InlineData("4")]
    [InlineData("481")]
    [InlineData("12.5")]
    public async Task Should_SayWhatToEnter_When_TheMinutesCannotBeRight(string minutes)
    {
        await GoOfflineAsync();

        await SetMinutesAsync(minutes);

        IElement problem = _screen.Find("#days [role=alert]"), input = _screen.Find("#days input[name=minutes]");
        Assert.Equal(
            "Nothing was saved. Enter a whole number of minutes from 5 to 480, or leave this empty.", problem.TextContent);
        Assert.Equal((problem.Id, "true", minutes),
            (input.GetAttribute("aria-describedby"), input.GetAttribute("aria-invalid"), input.GetAttribute("value")));
        Assert.Empty(Durations.All);
    }

    [Fact]
    public async Task Should_KeepWhatWasEntered_When_TheTabletIsFull()
    {
        await GoOfflineAsync();
        await SetMinutesAsync("60");
        await SetMinutesAsync("");
        _tablet.FillUp("durations");

        await SetMinutesAsync("90");

        Assert.StartsWith("The minutes are not saved. The tablet may be full.", _screen.Find("#days [role=alert]").TextContent);
        Assert.Equal("90", Entered());
        Assert.Contains("45m of 7h 30m", Text("#days .today"));
    }

    [Theory]
    [InlineData("MinutesChanged", "had other minutes by then than at your last Sync")]
    [InlineData("VisitSettled", "its minutes did not change")]
    public async Task Should_ExplainIt_When_TheServerLeftTheMinutes(string change, string expected)
    {
        await GoOfflineAsync();
        await SetMinutesAsync("90");
        (_tablet.IsOnline, _tablet.Changes, _tablet.ApiStatus) = (true, [change], System.Net.HttpStatusCode.InternalServerError);

        await ClickAsync("Sync");

        Assert.Equal("", Entered());
        await GoAsync(Durations.All.Single().Page);
        Assert.Contains(expected, _screen.Find(".notice").TextContent);
        await ClickAsync("Open on website");
        Assert.Equal(["https://website.test/rep/planner?selected=1"], _tablet.Opened);
    }

    private string? Entered() => _screen.Find("#days input[name=minutes]").GetAttribute("value");

    private async Task GoOfflineAsync()
    {
        await ClickAsync("Sign in");
        _tablet.IsOnline = false;
        await GoAsync("planner");
    }

    private async Task SetMinutesAsync(string minutes)
    {
        await _screen.Find("#days input[name=minutes]").ChangeAsync(minutes);
        await _screen.FindAll("#days form").Single(form => form.QuerySelector("input[name=minutes]") is not null).SubmitAsync();
    }
}

using System.Net;
using System.Text.Json;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;
using Sales.Tablet.Core.NotSupplied;
using Sales.Tablet.Core.Work;

namespace Sales.Tablet.UnitTests;

/// <summary>
///     A rep who tells customers what was not supplied, without a connection. It is Monday 28 December, 08:00. At the last
///     cut-off, Order 912 at Murphy's (1) lost Hand Cream and a product that the rep may not see, and Order 905 lost
///     everything. That one is for Quay Vets (40), which is somebody else's Location now.
/// </summary>
public sealed class OfflineNotSuppliedTests : TabletTestBase
{
    private static readonly DateTimeOffset CutOff = new(2026, 12, 23, 17, 0, 0, TimeSpan.Zero);
    private AnswerBook Answers => _app.Services.GetRequiredService<AnswerBook>();

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _tablet.Day = rep => Of(rep, _tablet.Clock.GetUtcNow());
        await ClickAsync("Sign in");
        _tablet.IsOnline = false;
    }

    [Fact]
    public async Task Should_SendThatTheCustomerWasToldAtTheNextSync_When_TheRepSaysSo()
    {
        Assert.Equal("2 Orders to tell customers about", Text("#not-supplied summary"));
        Assert.Equal("Murphy's Pharmacy", Text("#not-supplied-912 h3 a"));
        Assert.Equal(
            ["Murphy Group, Rathdrum", "Order 912: Accepted"],
            _screen.FindAll("#not-supplied-912 p").Select(line => line.TextContent));
        Assert.Equal(
            ["Hand Cream CRE-1", "3 not supplied: retired", "Unavailable product", "Not available to you", "2 not supplied: no longer in an active Range"],
            _screen.FindAll("#not-supplied-912 .counts div").Select(line => line.TextContent));
        Assert.Contains("Order 905: Cancelled", Text("#not-supplied-905"));
        Assert.Empty(_screen.FindAll("#not-supplied-905 h3 a"));
        Names.AssertStartWithTheirText(_screen);

        _tablet.Clock.Advance(TimeSpan.FromMinutes(65));
        await ClickAsync("Told them", "Told them about Order 912");
        await ClickAsync("Told them", "Told them about Order 905");
        Assert.Equal("No Orders left to tell customers about", Text("#not-supplied summary"));
        Assert.Equal("Told them at 09:05", Text("#not-supplied-912 .actions span"));
        Assert.Contains("2 Not supplied updates are not sent yet", Text("#unsent"));
        await RestartAsync("#today");
        Assert.Equal("Told them at 09:05", Text("#not-supplied-912 .actions span"));

        // Nobody else knows yet, so taking it back leaves nothing to send.
        await ClickAsync("Undo", "Undo Told them for Order 905");
        CapturedAnswer told = Assert.Single(Answers.All);
        Assert.Single(_tablet.Files("not-supplied"));
        await GoAsync(told.Page);
        Assert.Equal("Told them about Order 912", Text("h1"));

        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        (string path, JsonElement sent) = Assert.Single(_tablet.OthersSent);
        Assert.Equal("/api/v1/staff/rep/locations/1/orders/912/captured-told", path);
        Assert.True(sent.GetProperty("isTold").GetBoolean());
        Assert.Equal(told.SavedAt, sent.GetProperty("captured").GetProperty("at").GetDateTimeOffset());
        Assert.Contains("1 Not supplied update sent.", Day.Message!.Text);
        await ClickAsync("Open on website");
        Assert.Equal(["https://website.test/rep/locations/1/orders/912/details"], _tablet.Opened);
    }

    [Fact]
    public async Task Should_SendThatItIsTakenBack_When_TheServerKnowsThatTheCustomerWasTold()
    {
        await ToldOnTheServerAsync();

        await ClickAsync("Undo", "Undo Told them for Order 912");
        Assert.Equal("2 Orders to tell customers about", Text("#not-supplied summary"));
        await ClickAsync("Told them", "Told them about Order 912");
        Assert.Empty(Answers.All);
        Assert.Equal("Told them at 07:45", Text("#not-supplied-912 .actions span"));

        await ClickAsync("Undo", "Undo Told them for Order 912");
        (_tablet.IsOnline, _tablet.ApiStatus) = (true, HttpStatusCode.InternalServerError);
        await ClickAsync("Sync");
        Assert.False(Assert.Single(_tablet.OthersSent).Work.GetProperty("isTold").GetBoolean());

        // The day could not be downloaded, so it still has what was before.
        Assert.Equal("2 Orders to tell customers about", Text("#not-supplied summary"));
        Assert.Equal("Undo of Told them about Order 912", Assert.Single(Answers.All).Title);
    }

    [Fact]
    public async Task Should_KeepThatTheCustomerWasTold_When_TheRepSaidSoOnTheWebsiteLater()
    {
        await ToldOnTheServerAsync();
        await ClickAsync("Undo", "Undo Told them for Order 912");
        (_tablet.IsOnline, _tablet.ApiStatus, _tablet.Changes) = (true, HttpStatusCode.InternalServerError, ["ToldLater"]);

        await ClickAsync("Sync");

        Assert.Equal("1 Order to tell the customer about", Text("#not-supplied summary"));
        await GoAsync(Assert.Single(Answers.All).Page);
        Assert.Contains("You said on the website after this that you told the customer", Text("main"));
    }

    [Fact]
    public async Task Should_ClearTheLocationsOrders_When_TheRepRecordsACallThere()
    {
        await GoAsync("locations/1");
        Assert.Equal("1 Order to tell the customer about", Text("#not-supplied summary"));
        Assert.True(_screen.Find("#not-supplied details").HasAttribute("open"));
        Assert.Empty(_screen.FindAll("#not-supplied-905"));

        CallBook calls = _app.Services.GetRequiredService<CallBook>();
        CapturedCall call = calls.Start(Day.Snapshot!, Day.Snapshot!.FindLocation(1)!);
        (call.Channel, call.PitchNotes) = (CapturedCall.Phone, "Told them about the cream");
        await _screen.InvokeAsync(() => calls.KeepAsync(call));
        Assert.NotEmpty(_screen.FindAll("#not-supplied-912"));
        await _screen.InvokeAsync(() => calls.FinishAsync(call));

        Assert.Empty(_screen.FindAll("#not-supplied"));
        await GoAsync("");
        Assert.Empty(_screen.FindAll("#not-supplied-912"));
        Assert.NotEmpty(_screen.FindAll("#not-supplied-905"));
    }

    [Fact]
    public async Task Should_TakeTheOrderOffTheList_When_TheDayAfterTheRepToldTheCustomerBegins()
    {
        await ClickAsync("Told them", "Told them about Order 912");
        _tablet.Clock.Advance(TimeSpan.FromHours(15.5));
        Assert.NotEmpty(_screen.FindAll("#not-supplied-912"));

        _tablet.Clock.Advance(TimeSpan.FromMinutes(31));
        _screen.WaitForAssertion(() => Assert.Empty(_screen.FindAll("#not-supplied-912")));
        Assert.Equal(WorkState.Ready, Assert.Single(Answers.All).State);
    }

    [Fact]
    public async Task Should_SaySoAndChangeNothing_When_TheAnswerCantBeSaved()
    {
        await ClickAsync("Told them", "Told them about Order 905");
        _tablet.FillUp("not-supplied");

        await ClickAsync("Told them", "Told them about Order 912");

        Assert.Contains("Your answer for Order 912 is not saved.", Text("#not-supplied [role=alert]"));
        Assert.Equal("1 Order to tell the customer about", Text("#not-supplied summary"));
    }

    private async Task ToldOnTheServerAsync()
    {
        Func<string, RepSnapshot> before = _tablet.Day;
        _tablet.Day = rep => before(rep) is var day
            ? day with { NotSupplied = [day.NotSupplied[0] with { ToldAt = Of(rep, CutOff).TakenAt.AddDays(5).AddHours(-9.25) }, day.NotSupplied[1]] }
            : day;
        _tablet.IsOnline = true;
        await ClickAsync("Sync");
        _tablet.IsOnline = false;
    }

    private static RepSnapshot Of(string rep, DateTimeOffset at) => Days.Of(rep, at) with
    {
        NotSupplied =
        [
            new NotSuppliedOrderDto(
                new RecordedOrderDto(912, "Accepted", "None"), 1, "Murphy's Pharmacy", "Murphy Group", "Rathdrum", CutOff, null,
                [
                    new NotSuppliedLineDto(Days.Cream.Id, new SavedProductDto("CRE-1", "Hand Cream"), 3m, "Each", "Retired"),
                    new NotSuppliedLineDto(Guid.NewGuid(), null, 2m, "Each", "NoActiveRange")
                ]),
            new NotSuppliedOrderDto(
                new RecordedOrderDto(905, "Cancelled", "None"), 40, "Quay Vets", "Byrne Ltd", "Arklow", CutOff, null,
                [new NotSuppliedLineDto(Days.Gauze.Id, new SavedProductDto("GAU-1", "Gauze Roll"), 1.5m, "Metre", "Retired")])
        ]
    };
}

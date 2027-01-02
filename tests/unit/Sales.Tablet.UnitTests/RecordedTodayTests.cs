using System.Net;
using AngleSharp.Dom;
using Bunit;
using Sales.Tablet.Core.Calls;
using Sales.Tablet.Core.Day;

namespace Sales.Tablet.UnitTests;

/// <summary>The Calls and Orders of today on the tablet's Home.</summary>
public sealed class RecordedTodayTests : TabletTestBase
{
    [Fact]
    public async Task Should_ListWhatTheRepRecordedHere_When_ThereIsNoConnection()
    {
        await ClickAsync("Sign in");
        Assert.Contains("You have no Calls or Orders today.", Text("#recorded"));
        _tablet.IsOnline = false;
        await RecordCallAsync(1);
        _tablet.Clock.Advance(TimeSpan.FromMinutes(10));
        await ClickAsync("Take an Order");
        await OrderAsync("2");
        _tablet.Clock.Advance(TimeSpan.FromMinutes(20));
        await StartOrderAsync(2);
        await OrderAsync("3");
        _tablet.Clock.Advance(TimeSpan.FromMinutes(20));
        await StartOrderAsync(3);
        await AddAsync("1");

        await GoAsync("");

        // The Order that was taken on the Call is beneath it, and the last one is not finished.
        Assert.Equal(
            [
                "08:00 Murphy's Pharmacy Rathdrum, Murphy Group Phone Call: Ready to send View Order for €8.00: Ready to send View",
                "08:30 Harbour Chemist Arklow, Byrne Ltd Order for €12.00: Ready to send View",
                "08:50 Old Mill Stores Arklow, Murphy Group Order for €4.00: In progress View"
            ],
            Listed());
        Assert.Equal(
            $"calls/{Assert.Single(Day.Calls.All).Id}",
            _screen.Find("#recorded [aria-label=\"View Phone Call at Murphy's Pharmacy\"]").GetAttribute("href"));
        Names.AssertStartWithTheirText(_screen);
    }

    [Fact]
    public async Task Should_SayWhatBecameOfThem_When_ASyncBringsThemBack()
    {
        _tablet.Day = rep => WithServer(Days.Of(rep, _tablet.Clock.GetUtcNow()));
        await ClickAsync("Sign in");
        await RecordCallAsync(1);
        await ClickAsync("Take an Order");
        await OrderAsync("2");

        await ClickAsync("Sync");
        await GoAsync("");

        Assert.Equal(
            [
                "07:10 Keogh's Keogh Group, Gorey Order 70, ordered by Keogh's Head Office: Accepted, partly despatched",
                "08:00 Murphy's Pharmacy Murphy Group, Rathdrum Phone Call View Order 900: Pending View"
            ],
            Listed());

        // Another Order on that Call is not on the server yet.
        _tablet.IsOnline = false;
        await GoAsync($"calls/{Assert.Single(Day.Calls.All).Id}");
        await ClickAsync("Take another Order");
        await OrderAsync("1");
        await GoAsync("");
        Assert.EndsWith("Order 900: Pending View Order for €4.00: Ready to send View", Listed()[1]);
    }

    [Fact]
    public async Task Should_KeepWhatWasSent_When_TheSyncBroughtNoNewDay()
    {
        await ClickAsync("Sign in");
        await RecordCallAsync(2);
        _tablet.ApiStatus = HttpStatusCode.ServiceUnavailable;
        await ClickAsync("Sync");

        await GoAsync("");

        Assert.Equal(["08:00 Harbour Chemist Arklow, Byrne Ltd Phone Call: Sent View"], Listed());
    }

    [Fact]
    public async Task Should_ListTheCallOfAVisit_When_ItWasMadeToday()
    {
        _tablet.Day = rep =>
        {
            RepSnapshot day = Days.Of(rep, _tablet.Clock.GetUtcNow());
            TodaysVisitDto visit = day.Today.Visits[0];
            return day with
            {
                Today = day.Today with
                {
                    Visits =
                    [
                        visit with { MadeAt = day.TakenAt, Activity = Activity(day.TakenAt, 1, 80) },
                        visit with { LocationId = 2, MadeAt = day.TakenAt.AddDays(-1), Activity = Activity(day.TakenAt.AddDays(-1), 2, 79) }
                    ]
                }
            };
        };

        await ClickAsync("Sign in");

        Assert.Equal(["08:00 Place 1 Group, Town In-person Call"], Listed());

        static RecordedActivityDto Activity(DateTimeOffset at, int location, int call) =>
            new(at, location, $"Place {location}", "Group", "Town", call, CapturedCall.InPerson, false, []);
    }

    [Fact]
    public async Task Should_StartAnEmptyList_When_ANewDayBegins()
    {
        _tablet.Clock.Advance(TimeSpan.FromHours(12));
        await ClickAsync("Sign in");
        _tablet.IsOnline = false;
        await RecordCallAsync(1);
        await GoAsync("");
        Assert.Single(Listed());

        await _screen.InvokeAsync(() => _tablet.Clock.Advance(TimeSpan.FromHours(11)));

        _screen.WaitForAssertion(() => Assert.Contains("You have no Calls or Orders today.", Text("#recorded")));
    }

    /// <summary>Adds what the server knows: a branch's Order, and what it was sent from here.</summary>
    private RepSnapshot WithServer(RepSnapshot day) => day with
    {
        Today = day.Today with
        {
            Activities =
            [
                new RecordedActivityDto(
                    day.TakenAt.Date.AddHours(7).AddMinutes(10), 8, "Keogh's", "Keogh Group", "Gorey", null, null, false,
                    [new RecordedOrderDto(70, "Accepted", "Part") { OrderedBy = "Keogh's Head Office" }]),
                .. _tablet.CallsSaved.Values.Select(call => new RecordedActivityDto(
                    day.TakenAt, 1, "Murphy's Pharmacy", "Murphy Group", "Rathdrum", call, CapturedCall.Phone, false,
                    [.. _tablet.OrdersSaved.Values.Select(order => new RecordedOrderDto(order, "Pending", "None"))]))
            ]
        }
    };

    private string[] Listed() =>
        [.. _screen.FindAll("#recorded li").Select(row => string.Join(' ', row.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))];

    private async Task RecordCallAsync(int location)
    {
        await GoAsync($"locations/{location}");
        await ClickAsync("Record a Call");
        await _screen.Find("#channel-phone").ChangeAsync(CapturedCall.Phone);
        await _screen.Find("#pitch-notes").InputAsync("All fine.");
        await ClickAsync("Save Call");
    }

    private async Task StartOrderAsync(int location)
    {
        await GoAsync($"locations/{location}");
        await ClickAsync("Take an Order");
    }

    /// <summary>Puts Plasters, at €4.00 each, on the Order that is open.</summary>
    private async Task AddAsync(string quantity)
    {
        await _screen.Find("#product-search").InputAsync(Days.Plasters.Name);
        await ClickAsync("Add", $"Add: {Days.Plasters.Name}");
        await _screen.Find($"#quantity-{Days.Plasters.Id}").InputAsync(quantity);
    }

    private async Task OrderAsync(string quantity)
    {
        await AddAsync(quantity);
        await ClickAsync("Check Order");
        await ClickAsync("Save Order");
    }
}
